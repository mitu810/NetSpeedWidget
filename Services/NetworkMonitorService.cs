using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Threading.Tasks;

namespace NetSpeedWidget.Services
{
    public class NetworkMonitorService
    {
        private readonly NetworkSpeedCalculator _calculator = new();
        private readonly object _syncRoot = new();

        public NetworkMonitorService()
        {
            try
            {
                lock (_syncRoot)
                {
                    _calculator.Calculate(CreateSnapshot());
                }
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
            {
                AppLogService.Write("Initial network snapshot failed.", ex);
            }
        }

        private static NetworkSnapshot CreateSnapshot()
        {
            var counters = new List<NetworkTrafficCounter>();

            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!IsActiveNetworkInterface(nic))
                {
                    continue;
                }

                try
                {
                    var stats = nic.GetIPStatistics();
                    counters.Add(
                        new NetworkTrafficCounter(
                            stats.BytesReceived,
                            stats.BytesSent));
                }
                catch (Exception ex) when (ex is NetworkInformationException or NotSupportedException or PlatformNotSupportedException)
                {
                    try
                    {
                        var ipv4Stats = nic.GetIPv4Statistics();
                        counters.Add(
                            new NetworkTrafficCounter(
                                ipv4Stats.BytesReceived,
                                ipv4Stats.BytesSent));
                    }
                    catch (NetworkInformationException)
                    {
                        // Adapter disconnected mid-enumeration; skip.
                    }
                }
            }

            return NetworkSpeedCalculator.CreateSnapshot(counters, DateTime.UtcNow);
        }

        public async Task<(string Download, string Upload)> GetNetworkSpeedAsync()
        {
            return await Task.Run(() =>
            {
                lock (_syncRoot)
                {
                    var speed = _calculator.Calculate(CreateSnapshot());
                    return (speed.Download, speed.Upload);
                }
            }).ConfigureAwait(false);
        }

        private static bool IsActiveNetworkInterface(NetworkInterface nic)
        {
            return nic.OperationalStatus == OperationalStatus.Up &&
                   nic.NetworkInterfaceType is
                       NetworkInterfaceType.Wireless80211 or
                       NetworkInterfaceType.Ethernet or
                       NetworkInterfaceType.GigabitEthernet or
                       NetworkInterfaceType.FastEthernetFx or
                       NetworkInterfaceType.FastEthernetT;
        }

    }
}
