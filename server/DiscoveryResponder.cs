using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PcPilot.Server;

internal sealed class DiscoveryResponder : IDisposable
{
    private readonly UdpClient _udp;
    private readonly int _httpPort;
    private readonly CancellationTokenSource _cts = new();

    public DiscoveryResponder(int udpPort, int httpPort)
    {
        _httpPort = httpPort;
        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, udpPort));
        _udp.EnableBroadcast = true;
    }

    public void Start() => _ = Task.Run(LoopAsync);

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var result = await _udp.ReceiveAsync(_cts.Token);
                string text = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (text != "PCPILOT_DISCOVER") continue;

                byte[] reply = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    service = "pcpilot",
                    name = Environment.MachineName,
                    port = _httpPort,
                    version = Program.Version
                });
                await _udp.SendAsync(reply, reply.Length, result.RemoteEndPoint);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _udp.Close(); } catch { }
        _udp.Dispose();
    }
}
