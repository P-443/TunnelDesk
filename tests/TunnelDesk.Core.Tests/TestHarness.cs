using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Algorithms;
using Microsoft.DevTunnels.Ssh.Events;
using Microsoft.DevTunnels.Ssh.Tcp;
using TunnelDesk.Core.Forwarding;
using TunnelDesk.Core.Logging;
using TunnelDesk.Core.Models;
using TunnelDesk.Core.Networking;
using TunnelDesk.Core.Protocol;
using TunnelDesk.Core.Security;

namespace TunnelDesk.Core.Tests;

public sealed class TestHarness
{
    private static readonly List<string> TempDirs = [];
    private readonly List<string> _failures = [];

    public async Task<int> RunAsync()
    {
        var scenarios = new (string Name, Func<Task> Run)[]
        {
            ("secure credentials and account URL", SecureCredentialsAsync),
            ("fixed SSH endpoint on port 443", FixedEndpointAsync),
            ("account hosts include loopback and LAN IPv4", AccountHostsAsync),
            ("port owner resolution and guarded release", PortOwnerAsync),
            ("persistent host key", PersistentHostKeyAsync),
            ("real listener start/stop", StartStopCancellationAsync),
            ("self-loop rejection", SelfLoopRejectionAsync),
            ("SSH handshake, wrong and correct password", PasswordAndSessionLifecycleAsync),
            ("host key verification", HostKeyVerificationAsync),
            ("direct-tcpip loopback echo preserves hello", DirectTcpipEchoAsync),
            ("tcpip-forward create/cancel lifecycle", RemoteForwardLifecycleAsync),
            ("partial reads and clean EOF", PartialReadsAndEofAsync),
        };

        try
        {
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
        }
        finally
        {
            foreach (string dir in TempDirs)
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        Console.WriteLine($"{scenarios.Length - _failures.Count}/{scenarios.Length} scenarios passed");
        if (_failures.Count == 0) return 0;
        foreach (string failure in _failures) Console.WriteLine(failure);
        return 1;
    }

    private static Task SecureCredentialsAsync()
    {
        var first = CredentialGenerator.Create();
        var second = CredentialGenerator.Create();
        Require(System.Text.RegularExpressions.Regex.IsMatch(first.UserName, @"^u[A-Za-z0-9]{4}_[A-Za-z0-9]{4}$"),
            "standard username format uXXXX_XXXX");
        Require(System.Text.RegularExpressions.Regex.IsMatch(first.Password, @"^p[A-Za-z0-9]{6}$"),
            "standard password format pXXXXXX");
        Require(first.UserName != second.UserName && first.Password != second.Password, "credentials are random");
        Require(CredentialGenerator.Redact(first.Password) != first.Password, "password redacts");
        string url = first.AccountUrl("127.0.0.1", 2222);
        Require(url == $"ssh://{first.UserName}:{first.Password}@127.0.0.1:2222/#Local-SSH",
            "standard account URL");
        return Task.CompletedTask;
    }

    private static async Task PersistentHostKeyAsync()
    {
        string path = Path.Combine(NewTempDir(), "hostkey.pem");
        var store = new HostKeyStore(path);
        string first = await store.LoadOrCreateAsync();
        string second = await store.LoadOrCreateAsync();
        Require(first.Contains("PRIVATE KEY", StringComparison.Ordinal), "created PEM");
        Require(first == second, "host key persists");
    }

    private async Task StartStopCancellationAsync()
    {
        await using var server = new TunnelServer();
        var logs = new List<TunnelLogEntry>();
        server.LogReceived += (_, e) => logs.Add(e);
        var credential = CredentialGenerator.Create();
        var snapshot = await server.StartAsync(NewOptions(credential, port: 23022));
        Require(snapshot.IsRunning, "server running");
        Require(await CanConnectAsync(23022), "TCP listener is open");
        await server.StopAsync();
        Require(!server.GetSnapshot().IsRunning, "server stopped");
        Require(!await CanConnectAsync(23022), "TCP listener is closed");
        Require(logs.Any(e => e.Message.Contains("stopped", StringComparison.OrdinalIgnoreCase)), "stop is logged");
    }

    private static async Task SelfLoopRejectionAsync()
    {
        var logs = new List<TunnelLogEntry>();
        var guard = new LoopGuard(() => [new IPEndPoint(IPAddress.Loopback, 24022)], logs.Add);
        var decision = await guard.CheckAsync("127.0.0.1", 24022);
        Require(!decision.Allowed, "loop rejected");
        Require(decision.Reason.Contains("loop", StringComparison.OrdinalIgnoreCase), "actionable reason");
        Require(logs.Any(l => l.Severity == TunnelLogSeverity.Warning), "warning logged");

        await using var server = new TunnelServer();
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 24022));
        await using var client = await ConnectClientAsync(server, credential);
        try
        {
            await using var blocked = await client.Session.StreamToRemotePortAsync("127.0.0.1", 24022);
            throw new InvalidOperationException("SSH self-loop channel was accepted");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            Require(ex.Message.Contains("loop", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("prohibit", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("connect", StringComparison.OrdinalIgnoreCase),
                "SSH loop guard described the rejection");
        }
    }

    private async Task PasswordAndSessionLifecycleAsync()
    {
        await using var server = new TunnelServer();
        var logs = new List<TunnelLogEntry>();
        server.LogReceived += (_, e) => logs.Add(e);
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 25022));

        bool rejected = false;
        try
        {
            await using var bad = await ConnectClientAsync(server, credential, "wrong-password");
        }
        catch (Exception)
        {
            rejected = true;
        }
        Require(rejected, "wrong password rejected by real SSH handshake");

        await using var good = await ConnectClientAsync(server, credential);
        Require(good.Session.IsConnected, "authenticated SSH session is connected");
        Require(logs.Any(l => l.Message.Contains("authenticated", StringComparison.OrdinalIgnoreCase)),
            "authentication is logged");
    }

    private async Task HostKeyVerificationAsync()
    {
        var credential = CredentialGenerator.Create();
        var options = NewOptions(credential, port: 26022);
        await using var server = new TunnelServer();
        await server.StartAsync(options);
        await using var client = await ConnectClientAsync(server, credential);

        byte[] expected = ExpectedHostKeyBytes(await File.ReadAllTextAsync(options.HostKeyPath));
        byte[] actual = client.HostKey.GetPublicKeyBytes().ToArray();
        Require(expected.Length == actual.Length && expected.SequenceEqual(actual),
            "client observed the persistent RSA host key");
    }

    private async Task DirectTcpipEchoAsync()
    {
        await using var echo = new LoopbackEchoServer();
        echo.Start();
        await using var server = new TunnelServer();
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 27022));
        await using var client = await ConnectClientAsync(server, credential);

        string response = await SendSshEchoAsync(client.Session, echo.Port, "hello");
        Require(response == "echo:hello\n", $"expected echo:hello\\n, got {response}");
        Require(server.Metrics.BytesSent > 0 && server.Metrics.BytesReceived > 0,
            "forwarded bytes counted");
        await WaitForIdleAsync(server.Metrics);
        Require(server.Metrics.ActiveTunnelCount == 0, "no active tunnel leak");
    }

    private async Task RemoteForwardLifecycleAsync()
    {
        await using var echo = new LoopbackEchoServer();
        echo.Start();
        await using var server = new TunnelServer();
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 28022));
        await using var client = await ConnectClientAsync(server, credential);

        using var forwarder = await client.Session.ForwardFromRemotePortAsync(
            IPAddress.Loopback, 0, "127.0.0.1", echo.Port, CancellationToken.None);
        Require(forwarder is not null, "tcpip-forward accepted");
        string response = await TalkToPortAsync(forwarder!.RemotePort, "remote");
        Require(response == "echo:remote\n", $"remote echo returned {response}");

        forwarder.Dispose();
        await Task.Delay(200);
        Require(!await CanConnectAsync(forwarder.RemotePort), "cancel-tcpip-forward closed the listener");
    }

    private async Task PartialReadsAndEofAsync()
    {
        await using var echo = new LoopbackEchoServer();
        echo.Start();
        await using var server = new TunnelServer();
        var logs = new List<TunnelLogEntry>();
        server.LogReceived += (_, e) => logs.Add(e);
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 29022));
        await using var client = await ConnectClientAsync(server, credential);

        string response = await SendSshEchoAsync(client.Session, echo.Port, "bye");
        Require(response == "echo:bye\n", $"expected echo:bye\\n, got {response}");
        await WaitForIdleAsync(server.Metrics);
        Require(server.Metrics.BytesSent >= 8 && server.Metrics.BytesReceived >= 3,
            $"partial reads preserved bytes (sent={server.Metrics.BytesSent}, received={server.Metrics.BytesReceived})");
        Require(!logs.Any(l => l.Severity == TunnelLogSeverity.Error), "normal EOF is not an error");
    }

    private static async Task<TestClient> ConnectClientAsync(
        TunnelServer server, TunnelCredential credential, string? passwordOverride = null)
    {
        var config = new SshSessionConfiguration();
        config.AddService(typeof(PortForwardingService));
        var trace = new TraceSource("TunnelDesk.TestClient", SourceLevels.Off);
        var client = new SshClient(config, trace);
        int port = server.ListenerEndpoints[0].Port;
        var session = await client.OpenSessionAsync("127.0.0.1", port);

        IKeyPair? hostKey = null;
        session.Authenticating += (_, e) =>
        {
            if (e.AuthenticationType == SshAuthenticationType.ServerPublicKey) hostKey = e.PublicKey;
            e.AuthenticationTask = Task.FromResult<ClaimsPrincipal?>(
                new ClaimsPrincipal(new ClaimsIdentity()));
        };

        bool accepted = await session.AuthenticateAsync(
            (credential.UserName, passwordOverride ?? credential.Password));
        if (!accepted)
        {
            session.Dispose();
            client.Dispose();
            throw new InvalidOperationException("SSH authentication rejected");
        }

        if (hostKey is null) throw new InvalidOperationException("Server host key was not presented");
        return new TestClient(client, session, hostKey);
    }

    private static async Task<string> SendSshEchoAsync(SshClientSession session, int echoPort, string payload)
    {
        await using var stream = await session.StreamToRemotePortAsync("127.0.0.1", echoPort);
        byte[] bytes = Encoding.UTF8.GetBytes(payload + "\n");
        await stream.WriteAsync(bytes.AsMemory(0, 3));
        await stream.WriteAsync(bytes.AsMemory(3));
        await stream.FlushAsync();

        using var memory = new MemoryStream();
        byte[] buffer = new byte[64];
        string expected = "echo:" + payload + "\n";
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            if (read == 0) break;
            memory.Write(buffer, 0, read);
            if (Encoding.UTF8.GetString(memory.ToArray()) == expected) break;
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static async Task<string> TalkToPortAsync(int port, string payload)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        return await SendReadAsync(client, payload);
    }

    private static async Task<string> SendReadAsync(TcpClient client, string payload)
    {
        await using var stream = client.GetStream();
        byte[] bytes = Encoding.UTF8.GetBytes(payload + "\n");
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();

        using var memory = new MemoryStream();
        byte[] buffer = new byte[4096];
        string expected = "echo:" + payload + "\n";
        while (true)
        {
            int read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            if (read == 0) break;
            memory.Write(buffer, 0, read);
            if (Encoding.UTF8.GetString(memory.ToArray()) == expected) break;
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static async Task<bool> CanConnectAsync(int port)
    {
        using var client = new TcpClient();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task WaitForIdleAsync(TunnelMetrics metrics)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (metrics.ActiveTunnelCount != 0 && !cts.IsCancellationRequested)
            await Task.Delay(50, cts.Token);
    }

    private static byte[] ExpectedHostKeyBytes(string pem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        var keyPair = new Rsa.KeyPair();
        keyPair.ImportParameters(rsa.ExportParameters(includePrivateParameters: true));
        return keyPair.GetPublicKeyBytes().ToArray();
    }

    private static TunnelServerOptions NewOptions(TunnelCredential credential, int port) => new()
    {
        BindAddress = "127.0.0.1",
        Port = port,
        UserName = credential.UserName,
        Password = credential.Password,
        HostKeyPath = Path.Combine(NewTempDir(), "hostkey.pem")
    };

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "TunnelDesk.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        TempDirs.Add(dir);
        return dir;
    }

    private static Task FixedEndpointAsync()
    {
        Require(TunnelEndpoint.Port == 443, "SSH endpoint must be fixed to port 443");
        Require(TunnelEndpoint.BindAddress == "0.0.0.0", "SSH endpoint must listen on all interfaces");
        var credential = CredentialGenerator.Create();
        Require(credential.AccountUrl("127.0.0.1", TunnelEndpoint.Port).EndsWith(":443/#Local-SSH", StringComparison.Ordinal),
            "account URL must use the fixed port");
        return Task.CompletedTask;
    }

    private static Task AccountHostsAsync()
    {
        var hosts = AccountHosts.List();
        Require(hosts.Any(h => h.Address == "127.0.0.1"), "loopback host must be offered");
        Require(hosts.All(h => h.Address != "0.0.0.0"), "wildcard address must not be offered as an account host");
        Require(hosts.All(h => h.Family == AddressFamily.InterNetwork), "account hosts must be IPv4");
        Require(hosts.Select(h => h.Address).Distinct().Count() == hosts.Count, "account hosts must be unique");
        return Task.CompletedTask;
    }

    private static async Task PortOwnerAsync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var owner = WindowsPortOwner.Find(port);
        Require(owner is not null && owner.ProcessId == Environment.ProcessId,
            "the test listener owner must resolve to this process");

        var blocked = PortReleaser.Release(owner!);
        Require(!blocked.Released && blocked.Message.Contains("protected", StringComparison.OrdinalIgnoreCase),
            "releasing the current process must be refused");

        listener.Stop();
        int childPort = ReserveFreePort();
        var start = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -Command \"$l=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,{childPort}); $l.Start(); Start-Sleep -Seconds 20\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start test listener process.");
        try
        {
            PortOwner? childOwner = null;
            for (int attempt = 0; attempt < 50 && childOwner is null; attempt++)
            {
                var candidate = WindowsPortOwner.Find(childPort);
                if (candidate?.ProcessId == child.Id) childOwner = candidate;
                else await Task.Delay(100);
            }

            Require(childOwner is not null, "child listener owner must resolve");
            var released = PortReleaser.Release(childOwner!);
            Require(released.Released, released.Message);
            Require(child.WaitForExit(5000), "port owner process must stop");
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
    }

    private static int ReserveFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class TestClient : IAsyncDisposable
    {
        private readonly SshClient _owner;

        public TestClient(SshClient owner, SshClientSession session, IKeyPair hostKey)
        {
            _owner = owner;
            Session = session;
            HostKey = hostKey;
        }

        public SshClientSession Session { get; }
        public IKeyPair HostKey { get; }

        public ValueTask DisposeAsync()
        {
            Session.Dispose();
            _owner.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
