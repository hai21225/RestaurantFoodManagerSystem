using System.Net;
using System.Net.Sockets;
using RestaurantFoodManagerSystem.Infrastructure.Ai;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

public sealed class QwenHttpConnectionTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task ConnectsToIpv4ListenerAndTransfersBytes(string host)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var accepting = listener.AcceptTcpClientAsync(deadline.Token);
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            await using var stream = await QwenHttpConnection.ConnectAsync(new(host, port), deadline.Token);
            using var peer = await accepting;
            await stream.WriteAsync(new byte[] { 42 }, deadline.Token);
            var data = new byte[1];
            Assert.Equal(1, await peer.GetStream().ReadAsync(data, deadline.Token));
            Assert.Equal(42, data[0]);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task HonorsCancellationBeforeResolvingOrOpeningSocket()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await QwenHttpConnection.ConnectAsync(new("localhost", 1), cancelled.Token));
    }
}
