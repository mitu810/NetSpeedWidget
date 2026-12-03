using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace NetSpeedWidget.Services;

public static class HardwareTaskService
{
    /// <summary>卸载时移除当前安装标识的采集任务，不操作其他安装或用户任务。</summary>
    public static void Unregister(string pipeName)
    {
        object? scheduler = null;
        object? folder = null;
        object? task = null;
        try
        {
            scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!);
            dynamic service = scheduler!;
            service.Connect();
            folder = service.GetFolder("\\");
            task = ((dynamic)folder).GetTask(pipeName);
            ((dynamic)task).Stop(0);
            ((dynamic)folder).DeleteTask(pipeName, 0);
        }
        catch (Exception ex) when ((ex is COMException or FileNotFoundException) &&
            ex.HResult == unchecked((int)0x80070002)) { }
        finally
        {
            ReleaseComObject(task);
            ReleaseComObject(folder);
            ReleaseComObject(scheduler);
        }

        try
        {
            var installDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "NetSpeedWidget",
                "Hardware",
                pipeName);
            if (Directory.Exists(installDirectory))
            {
                Directory.Delete(installDirectory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            AppLogService.Write("Skipped deleting hardware helper directory during unregister.", ex);
        }
    }

    /// <summary>按安装标识查询或启动当前用户的硬件采集任务。</summary>
    public static bool TryRun(string pipeName)
    {
        object? scheduler = null;
        object? folder = null;
        object? task = null;
        try
        {
            scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!);
            dynamic service = scheduler!;
            service.Connect();
            folder = service.GetFolder("\\");
            task = ((dynamic)folder).GetTask(pipeName);
            if (!((dynamic)task).Enabled) return false;
            ((dynamic)task).Run(null);
            return true;
        }
        // 任务不存在是首次授权的正常状态，COM 互操作会将该 HRESULT 转为 FileNotFoundException。
        catch (Exception ex) when (ex is COMException or FileNotFoundException or UnauthorizedAccessException)
        {
            if (ex.HResult != unchecked((int)0x80070002))
                AppLogService.Write("Failed to start existing hardware task.", ex);
            return false;
        }
        finally
        {
            ReleaseComObject(task);
            ReleaseComObject(folder);
            ReleaseComObject(scheduler);
        }
    }

    /// <summary>从已提升权限的采集程序注册登录任务，持久程序保存在管理员保护目录。</summary>
    public static void Install(string pipeName, string userSid)
    {
        // 1. 只允许同一用户提升权限，避免把任务注册到另一个账户。
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User?.Value != userSid || !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("硬件采集授权需由当前登录用户提升权限。");
        if (!pipeName.StartsWith("NetSpeedWidget.Hardware.", StringComparison.Ordinal) || pipeName.Length != 48)
            throw new ArgumentException("采集任务标识无效。");
        var source = AppContext.BaseDirectory;
        var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NetSpeedWidget", "Hardware", pipeName, new DirectoryInfo(source).Name);
        Directory.CreateDirectory(target);
        // 2. 将自包含辅助程序及依赖复制到受保护目录，计划任务不执行用户可改写的文件。
        var sourceExe = Path.Combine(source, "NetSpeedWidget.Hardware.exe");
        var sourceStamp = File.Exists(sourceExe)
            ? $"{File.GetLastWriteTimeUtc(sourceExe).Ticks}:{new FileInfo(sourceExe).Length}"
            : string.Empty;
        var ready = Path.Combine(target, "ready.marker");
        var installedStamp = File.Exists(ready) ? File.ReadAllText(ready) : null;
        if (!string.Equals(installedStamp, sourceStamp, StringComparison.Ordinal) || string.IsNullOrEmpty(sourceStamp))
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                var destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, true);
            }
            File.WriteAllText(ready, sourceStamp);
        }
        object? scheduler = null;
        object? folder = null;
        object? definition = null;
        object? registrationInfo = null;
        object? principal = null;
        object? settings = null;
        object? triggers = null;
        object? trigger = null;
        object? actions = null;
        object? action = null;
        object? task = null;
        try
        {
            // 3. 使用交互登录和最高可用权限，不保存密码、不使用 SYSTEM。
            scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!);
            dynamic service = scheduler!;
            service.Connect();
            definition = service.NewTask(0);
            dynamic def = definition;
            registrationInfo = def.RegistrationInfo;
            ((dynamic)registrationInfo).Description = "NetSpeedWidget：仅通过当前用户本机管道提供硬件指标。";
            principal = def.Principal;
            ((dynamic)principal).UserId = userSid;
            ((dynamic)principal).LogonType = 3;
            ((dynamic)principal).RunLevel = 1;
            settings = def.Settings;
            ((dynamic)settings).DisallowStartIfOnBatteries = false;
            ((dynamic)settings).StopIfGoingOnBatteries = false;
            ((dynamic)settings).ExecutionTimeLimit = "PT0S";
            ((dynamic)settings).MultipleInstances = 2;
            triggers = def.Triggers;
            trigger = ((dynamic)triggers).Create(9);
            ((dynamic)trigger).UserId = userSid;
            ((dynamic)trigger).Delay = "PT10S";
            actions = def.Actions;
            action = ((dynamic)actions).Create(0);
            ((dynamic)action).Path = Path.Combine(target, "NetSpeedWidget.Hardware.exe");
            ((dynamic)action).WorkingDirectory = target;
            ((dynamic)action).Arguments = "--serve --pipe " + pipeName;
            folder = service.GetFolder("\\");
            task = ((dynamic)folder).RegisterTaskDefinition(pipeName, definition, 6, userSid, null, 3, null);
            // 4. 重新授权可能替换旧版采集程序；先停掉旧实例，再启动新路径。
            ((dynamic)task).Stop(0);
            ((dynamic)task).Run(null);
        }
        finally
        {
            ReleaseComObject(task);
            ReleaseComObject(action);
            ReleaseComObject(actions);
            ReleaseComObject(trigger);
            ReleaseComObject(triggers);
            ReleaseComObject(settings);
            ReleaseComObject(principal);
            ReleaseComObject(registrationInfo);
            ReleaseComObject(definition);
            ReleaseComObject(folder);
            ReleaseComObject(scheduler);
        }
    }

    private static void ReleaseComObject(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            Marshal.FinalReleaseComObject(comObject);
        }
    }
}
