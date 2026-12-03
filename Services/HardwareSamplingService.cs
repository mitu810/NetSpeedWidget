using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using NetSpeedWidget.Models;

namespace NetSpeedWidget.Services;

public sealed class HardwareSamplingService : IDisposable
{
    private readonly string _userSid;
    private readonly string _pipeName;
    private readonly object _syncRoot = new();
    private CancellationTokenSource? _cancellation;
    private Task? _receiver;
    private HardwareStatusSnapshot _snapshot = HardwareStatusSnapshot.CreateUnavailable();
    private DateTime _lastReceivedUtc;
    private volatile string _state = "尚未授权硬件采集";
    public string State { get => _state; private set => _state = value; }

    public HardwareSamplingService()
    {
        using var identity = WindowsIdentity.GetCurrent();
        _userSid = identity.User!.Value;
        _pipeName = HardwareSamplingProtocol.GetPipeName(_userSid, AppPaths.ExecutableDirectory);
    }

    /// <summary>启动当前用户专用管道并尝试运行已授权任务，启动时不会弹出 UAC。</summary>
    public void Start()
    {
        var taskStarted = HardwareTaskService.TryRun(_pipeName);
        lock (_syncRoot)
        {
            if (_cancellation is not null) return;
            State = taskStarted ? "等待硬件采集连接" : "请点击授权硬件采集";
            _cancellation = new CancellationTokenSource();
            _receiver = ReceiveAsync(_cancellation.Token);
        }
    }

    /// <summary>仅从用户主动点击的入口请求 UAC，注册受保护的采集程序和登录任务。</summary>
    public async Task AuthorizeAsync()
    {
        try
        {
            // 1. 初次没有任务时仍启动接收端；全部准备操作均在授权错误边界内。
            Start();
            State = "等待硬件采集授权";
            var helper = await Task.Run(ExtractHelper);
            var start = new ProcessStartInfo(helper) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            start.ArgumentList.Add("--authorize");
            start.ArgumentList.Add("--pipe"); start.ArgumentList.Add(_pipeName);
            start.ArgumentList.Add("--user"); start.ArgumentList.Add(_userSid);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动硬件采集授权程序。");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0) throw new InvalidOperationException("授权失败：请使用当前登录用户的管理员权限。详见开发文档。");
            State = "已授权，等待采集连接";
        }
        catch (Exception ex)
        {
            State = ex is Win32Exception win32 && win32.NativeErrorCode == 1223 ? "已取消授权，网速仍正常运行" : ex.Message;
            AppLogService.Write("Hardware sampling authorization failed.", ex);
        }
    }

    /// <summary>获取最近的硬件快照，连接中断后不继续显示旧温度。</summary>
    public HardwareStatusSnapshot GetStatus()
    {
        lock (_syncRoot)
            return DateTime.UtcNow - _lastReceivedUtc < TimeSpan.FromSeconds(5) ? _snapshot : HardwareStatusSnapshot.CreateUnavailable();
    }

    /// <summary>停止管道接收，关闭管道后辅助进程自行退出。</summary>
    public void Stop()
    {
        CancellationTokenSource? cancellation;
        lock (_syncRoot)
        {
            cancellation = _cancellation;
            _cancellation = null;
            _lastReceivedUtc = default;
        }

        if (cancellation is not null)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }

    public void Dispose() => Stop();

    private async Task ReceiveAsync(CancellationToken cancellationToken)
    {
        // 1. ACL 只授予当前 SID，允许同一用户的普通进程与提升进程通信。
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(_userSid), PipeAccessRights.FullControl, AccessControlType.Allow));
        var retryDelayMs = 1000;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var pipe = NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
                await pipe.WaitForConnectionAsync(cancellationToken);
                var peer = string.Empty;
                pipe.RunAsClient(() =>
                {
                    using var clientIdentity = WindowsIdentity.GetCurrent();
                    peer = clientIdentity.User?.Value ?? string.Empty;
                });
                if (peer != _userSid) continue;
                // 2. 接收有界快照；IPC 只传指标，不接受执行命令。
                while (!cancellationToken.IsCancellationRequested)
                {
                    var snapshot = await HardwareSamplingProtocol.ReadAsync(pipe, cancellationToken);
                    lock (_syncRoot) { _snapshot = snapshot; _lastReceivedUtc = DateTime.UtcNow; }
                    retryDelayMs = 1000;
                    State = "硬件采集已连接";
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                State = "硬件采集连接中断";
                AppLogService.Write("Hardware sampling connection ended.", ex);
                try { await Task.Delay(retryDelayMs, cancellationToken); }
                catch (OperationCanceledException) { return; }
                retryDelayMs = Math.Min(retryDelayMs * 2, 10000);
            }
        }
    }

    private static string ExtractHelper()
    {
        // 1. 单文件版将辅助程序完整自包含目录作为资源，按内容哈希解压到版本目录。
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("NetSpeedWidget.Hardware.zip");
        if (resource is null)
        {
            var adjacent = Path.Combine(AppPaths.ExecutableDirectory, "Hardware", "NetSpeedWidget.Hardware.exe");
            if (File.Exists(adjacent)) return adjacent;
            throw new FileNotFoundException("未找到硬件辅助程序，请使用正式发布包。");
        }
        var hash = Convert.ToHexString(SHA256.HashData(resource))[..16];
        resource.Position = 0;
        var directory = Path.Combine(AppPaths.CacheDirectory, "HelperPackages", hash);
        var exePath = Path.Combine(directory, "NetSpeedWidget.Hardware.exe");
        var markerPath = Path.Combine(directory, "ready.marker");
        if (File.Exists(exePath) && File.Exists(markerPath))
        {
            return exePath;
        }
        Directory.CreateDirectory(directory);
        // 2. 按内容哈希目录解压自包含辅助程序。
        using var archive = new ZipArchive(resource, ZipArchiveMode.Read);
        archive.ExtractToDirectory(directory, true);
        File.WriteAllText(markerPath, hash);
        return exePath;
    }
}
