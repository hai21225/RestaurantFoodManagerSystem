using System.Net;
using System.Net.Sockets;

namespace RestaurantFoodManagerSystem.Infrastructure.Ai;

public static class QwenHttpConnection
{
    public static async ValueTask<Stream> ConnectAsync(DnsEndPoint endpoint, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct);
        Exception? lastError = null;
        // Ngrok có cả A/AAAA; thử IPv4 trước để tránh tuyến IPv6 treo chiếm hết timeout của Qwen.
        foreach (var address in addresses.OrderBy(x => x.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), attempt.Token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception error)
            {
                socket.Dispose();
                ct.ThrowIfCancellationRequested();
                if (error is not (SocketException or OperationCanceledException)) throw;
                lastError = error;
            }
        }
        throw new HttpRequestException("Không kết nối được máy chủ Qwen qua các địa chỉ hiện có.", lastError);
    }
}
