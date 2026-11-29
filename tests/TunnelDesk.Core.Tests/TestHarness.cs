using System.Net;
using System.Net.Sockets;
using System.Text;
using TunnelDesk.Core.Forwarding;
using TunnelDesk.Core.Logging;
using TunnelDesk.Core.Models;
using TunnelDesk.Core.Protocol;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.Tests;

public sealed class TestHarness
{
    private readonly List<string> _failures = [];
    private readonly List<TunnelLogEntry> _logs = [];

    public async Task<int> RunAsync()
    {
        var scenarios = new (string Name, Func<Task> Run)[]
        {
            ("secure credentials", SecureCredentialsAsync),
            ("persistent host key", PersistentHostKeyAsync),
            ("start/stop cancellation", StartStopCancellationAsync),
            ("self-loop rejection", SelfLoopRejectionAsync),
            ("password and session lifecycle", PasswordAndSessionLifecycleAsync),
            ("direct-tcpip loopback echo preserves hello", DirectTcpipEchoAsync),
            ("tcpip-forward create/cancel lifecycle", RemoteForwardLifecycleAsync),
            ("half-close preserves bye and metrics", HalfCloseMetricsAsync),
        };

        foreach (var scenario in scenarios)
        {
            try
            {
                await scenario.Run();
                Console.WriteLine($"PASS {scenario.Name}");
            }
            catch (Exception ex)
            {
                _failures.Add($"{scenario.Name}: {ex.GetType().Name}: {ex.Message}");
                Console.WriteLine($"FAIL {scenario.Name}: {ex.Message}");
            }
        }

        Console.WriteLine($"{scenarios.Length - _failures.Count}/{scenarios.Length} scenarios passed");
        if (_failures.Count == 0) return 0;
        foreach (string failure in _failures) Console.WriteLine(failure);
        return 1;
    }

    private Task SecureCredentialsAsync()
    {
        var first = CredentialGenerator.Create();
        var second = CredentialGenerator.Create();
        Require(first.UserName == "tunneldesk", "default username is stable");
        Require(first.Password.Length >= 24, "password length");
        Require(first.Password != second.Password, "passwords are random");
        Require(CredentialGenerator.Redact(first.Password) != first.Password, "password redacts");
        return Task.CompletedTask;
    }

    private static async Task PersistentHostKeyAsync()
    {
        string dir = NewTempDir();
        string keyPath = Path.Combine(dir, "hostkey.pem");
        var store = new HostKeyStore(keyPath);
        string first = await store.LoadOrCreateAsync();
        string second = await store.LoadOrCreateAsync();
        Require(first.Contains("PRIVATE KEY", StringComparison.Ordinal), "created PEM");
        Require(first == second, "host key persists");
    }

    private async Task StartStopCancellationAsync()
    {
        await using var server = new TunnelServer();
        server.LogReceived += (_, e) => _logs.Add(e);
        var credential = CredentialGenerator.Create();
        var snapshot = await server.StartAsync(NewOptions(credential, port: 23022));
        Require(snapshot.IsRunning, "server running");
        await server.StopAsync();
        Require(!server.GetSnapshot().IsRunning, "server stopped");
        Require(_logs.Any(e => e.Message.Contains("stopped", StringComparison.OrdinalIgnoreCase)), "stop is logged");
    }

    private async Task SelfLoopRejectionAsync()
    {
        var logs = new List<TunnelLogEntry>();
        var guard = new LoopGuard(() => [new IPEndPoint(IPAddress.Loopback, 24022)], logs.Add);
        var decision = await guard.CheckAsync("127.0.0.1", 24022);
        Require(!decision.Allowed, "loop rejected");
        Require(decision.Reason.Contains("loop", StringComparison.OrdinalIgnoreCase), "actionable reason");
        Require(logs.Any(l => l.Severity == TunnelLogSeverity.Warning), "warning logged");
    }

    private async Task PasswordAndSessionLifecycleAsync()
    {
        await using var server = new TunnelServer();
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 25022));
        Require(!server.ValidateCredential(credential.UserName, "wrong"), "bad password rejected");
        await using var session = server.CreateSession(credential.UserName, credential.Password);
        Require(session.Id != Guid.Empty, "session opened");
        await server.StopAsync();
    }

    private async Task DirectTcpipEchoAsync()
    {
        await using var echo = new LoopbackEchoServer();
        echo.Start();
        var metrics = new TunnelMetrics();
        var guard = new LoopGuard(() => [new IPEndPoint(IPAddress.Loopback, 1)]);
        var service = new ForwardingService(metrics, guard, _logs.Add);
        string response = await RunThroughAcceptedStreamAsync(stream => service.OpenDirectAsync(stream, "127.0.0.1", echo.Port), "hello");
        Require(response == "echo:hello", $"expected echo:hello, got {response}");
        Require(metrics.ActiveTunnelCount == 0, "no active tunnel leak");
    }

    private async Task RemoteForwardLifecycleAsync()
    {
        await using var echo = new LoopbackEchoServer();
        echo.Start();
        var metrics = new TunnelMetrics();
        var service = new ForwardingService(metrics, new LoopGuard(() => []), _logs.Add);
        await using var listener = new ForwardListener(IPAddress.Loopback, 0, async ct =>
        {
            var outbound = new TcpClient();
            await outbound.ConnectAsync(IPAddress.Loopback, echo.Port, ct);
            return outbound;
        }, service, _logs.Add);
        listener.Start();
        string response = await TalkToPortAsync(listener.EndPoint.Port, "remote");
        Require(response == "echo:remote", $"remote echo returned {response}");
        await listener.DisposeAsync();
        Require(metrics.ActiveTunnelCount == 0, "listener disposed without active tunnels");
    }

    private async Task HalfCloseMetricsAsync()
    {
        await using var echo = new LoopbackEchoServer();
        echo.Start();
        var metrics = new TunnelMetrics();
        var service = new ForwardingService(metrics, new LoopGuard(() => []), _logs.Add);
        string response = await RunThroughAcceptedStreamAsync(stream => service.OpenDirectAsync(stream, "localhost", echo.Port), "bye");
        Require(response == "echo:bye", $"expected echo:bye, got {response}");
        Require(metrics.BytesSent >= 3, "sent bytes updated");
        Require(metrics.BytesReceived >= 8, "received bytes updated");
        Require(metrics.ActiveTunnelCount == 0, "active tunnels return to zero");
        Require(!_logs.Any(l => l.Severity == TunnelLogSeverity.Error), "normal EOF not error logged");
    }

    private static TunnelServerOptions NewOptions(TunnelCredential credential, int port) => new()
    {
        BindAddress = "127.0.0.1",
        Port = port,
        UserName = credential.UserName,
        Password = credential.Password,
        HostKeyPath = Path.Combine(NewTempDir(), "hostkey.pem")
    };

    private static async Task<string> RunThroughAcceptedStreamAsync(Func<Stream, Task> runServerSide, string payload)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task<TcpClient> accept = listener.AcceptTcpClientAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using TcpClient accepted = await accept;
        Task serverTask = runServerSide(accepted.GetStream());
        string response = await SendReadAndHalfCloseAsync(client, payload);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
        return response;
    }

    private static async Task<string> TalkToPortAsync(int port, string payload)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        return await SendReadAndHalfCloseAsync(client, payload);
    }

    private static async Task<string> SendReadAndHalfCloseAsync(TcpClient client, string payload)
    {
        await using var stream = client.GetStream();
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
        client.Client.Shutdown(SocketShutdown.Send);
        using var memory = new MemoryStream();
        var buffer = new byte[4096];
        string expected = "echo:" + payload;
        while (true)
        {
            int read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            if (read == 0) break;
            memory.Write(buffer, 0, read);
            string current = Encoding.UTF8.GetString(memory.ToArray());
            if (current == expected) return current;
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "TunnelDesk.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
