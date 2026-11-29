using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TunnelDesk.Core.Tests;

internal static class ForwardingTests
{
    public static async Task DirectForwardEchoAsync()
    {
        await using var echo = await TestInfrastructure.StartEchoAsync().ConfigureAwait(false);
        await using var server = await TestInfrastructure.StartServerAsync().ConfigureAwait(false);
        await using var client = new SshTestClient();
        await client.ConnectAsync(server.Endpoint).ConfigureAwait(false);
        var channel = await client.OpenDirectAsync("127.0.0.1", echo.Endpoint.Port).ConfigureAwait(false);
        await channel.SendAsync("hello").ConfigureAwait(false);
        TestAssert.Equal("echo:hello", await channel.ReadTextAsync().ConfigureAwait(false), "Direct channel should carry echo payload.");
    }

    public static async Task LoopPreventionAsync()
    {
        await using var server = await TestInfrastructure.StartServerAsync().ConfigureAwait(false);
        await using var client = new SshTestClient();
        await client.ConnectAsync(server.Endpoint).ConfigureAwait(false);
        var result = await client.TryOpenDirectAsync("127.0.0.1", server.Endpoint.Port).ConfigureAwait(false);
        TestAssert.Contains("Loop", result, "Loop prevention should reject connecting back to the SSH listener.");
        TestAssert.True(server.Log.Snapshot().Any(item => item.Category == "loop-prevention"), "Loop prevention should be logged.");
    }

    public static async Task RemoteForwardAndCancelAsync()
    {
        await using var server = await TestInfrastructure.StartServerAsync().ConfigureAwait(false);
        await using var client = new SshTestClient();
        await client.ConnectAsync(server.Endpoint).ConfigureAwait(false);
        var remotePort = await client.StartRemoteAsync(IPAddress.Loopback, 0).ConfigureAwait(false);
        using var external = new TcpClient();
        await external.ConnectAsync(IPAddress.Loopback, remotePort).ConfigureAwait(false);
        var incoming = await client.AcceptIncomingAsync().ConfigureAwait(false);
        await incoming.SendAsync("from-client-side").ConfigureAwait(false);
        var buffer = new byte[64];
        var read = await external.GetStream().ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        TestAssert.Equal("from-client-side", Encoding.UTF8.GetString(buffer, 0, read), "Remote forwarded connection should receive channel data.");
        TestAssert.True(await client.CancelRemoteAsync(remotePort).ConfigureAwait(false), "Remote listener should cancel.");
    }

    public static async Task HalfCloseMetricsAndLogsAsync()
    {
        await using var echo = await TestInfrastructure.StartEchoAsync().ConfigureAwait(false);
        await using var server = await TestInfrastructure.StartServerAsync().ConfigureAwait(false);
        await using var client = new SshTestClient();
        await client.ConnectAsync(server.Endpoint).ConfigureAwait(false);
        var channel = await client.OpenDirectAsync("127.0.0.1", echo.Endpoint.Port).ConfigureAwait(false);
        await channel.SendAsync("bye").ConfigureAwait(false);
        TestAssert.Equal("echo:bye", await channel.ReadTextAsync().ConfigureAwait(false), "Echo before half-close should succeed.");
        await channel.SendEofAsync().ConfigureAwait(false);
        await channel.WaitForEofAsync().ConfigureAwait(false);
        TestAssert.True(server.Metrics.BytesFromClient >= 3, "Bytes from client should be counted.");
        TestAssert.True(server.Metrics.BytesToClient >= 8, "Bytes to client should be counted.");
        await channel.CloseAsync().ConfigureAwait(false);
        TestAssert.True(server.Log.Snapshot().Any(item => item.Category is "direct-tcpip" or "channel"), "Forwarding activity should be logged.");
    }
}
