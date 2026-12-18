using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PcPilot.Server;

internal static class NetInfo
{
    public static string LocalAddress
    {
        get
        {
            try
            {
                var best = new List<(int score, string addr)>();
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                    int typeScore = ni.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet ? 0 : 10;

                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (IPAddress.IsLoopback(ua.Address)) continue;

                        string addr = ua.Address.ToString();
                        bool isPrivate = addr.StartsWith("192.168.") || addr.StartsWith("10.")
                            || addr.StartsWith("172.16.") || addr.StartsWith("172.17.")
                            || addr.StartsWith("172.18.") || addr.StartsWith("172.19.")
                            || addr.StartsWith("172.2") || addr.StartsWith("172.30.") || addr.StartsWith("172.31.");
                        best.Add((typeScore + (isPrivate ? 0 : 5), addr));
                    }
                }

                if (best.Count > 0)
                    return best.OrderBy(x => x.score).First().addr;
            }
            catch { }

            return "127.0.0.1";
        }
    }

    public static string PrimaryUrl => $"http://{LocalAddress}:{Program.HttpPort}";

    public static IEnumerable<string> AllAddresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        list.Add($"{ua.Address}:{Program.HttpPort}");
                }
            }
        }
        catch { }
        return list;
    }
}
