using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
            ("TLS/SNI handshake with a matching certificate", TlsSniHandshakeAsync),
            ("UDP gateway badvpn frame round-trip", UdpGatewayFrameAsync),
            ("UDP gateway DNS override", UdpGatewayDnsOverrideAsync),
            ("UDP gateway rejects loopback tunnel targets", UdpGatewayRejectsLoopTargetsAsync),
            ("direct-tcpip reaches the embedded UDP gateway", DirectTcpipToGatewayAsync),
            ("credential stays stable across restart", CredentialStabilityAsync),
            ("automatic outbound interface detection", OutboundDetectionAsync),
            ("DNS resolver handles literals and localhost", DnsResolverBasicsAsync),
            ("outbound connector reaches a local listener", OutboundConnectorAsync),
            ("explicit NIC never falls back to the VPN route", BoundConnectorNeverUsesVpnRouteAsync),
            ("outbound routing selects primary non-virtual interface", OutboundRoutingSelectionAsync),
            ("direct-tcpip failure does not tear down SSH session", DirectTcpIpFailureIsolationAsync),
            ("internet direct-tcpip through the server (opt-in)", InternetForwardAsync),
            ("live app account forwards real internet (opt-in)", LiveAppInternetAsync),
            ("abrupt client disconnect stays quiet", AbruptDisconnectAsync),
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
                    _failures.Add($"{scenario.Name}: {ex}");
                    Console.WriteLine($"FAIL {scenario.Name}: {ex}");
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
        foreach (string failure in _failures) Console.Error.WriteLine(failure);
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

    private async Task TlsSniHandshakeAsync()
    {
        await using var server = new TunnelServer();
        var logs = new List<TunnelLogEntry>();
        server.LogReceived += (_, e) => logs.Add(e);
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 30022));

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, 30022);
        await using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: true);

        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "edu.example.test",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = (_, _, _, _) => true
        });

        var certificate = ssl.RemoteCertificate as X509Certificate2;
        Require(certificate is not null, "server presented a certificate");
        Require(certificate!.GetNameInfo(X509NameType.SimpleName, false) == "edu.example.test",
            "certificate CN matches the requested SNI");
        Require(certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>()
                    .Any(e => e.EnumerateDnsNames().Contains("edu.example.test")),
            "certificate SAN matches the requested SNI");
        Require(logs.Any(l => l.Message.Contains("SNI", StringComparison.OrdinalIgnoreCase)),
            "SNI host is logged");

        byte[] banner = Encoding.ASCII.GetBytes("SSH-2.0-TunnelDeskTest\r\n");
        await ssl.WriteAsync(banner);
        await ssl.FlushAsync();

        using var response = new MemoryStream();
        byte[] buffer = new byte[256];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!Encoding.ASCII.GetString(response.ToArray()).Contains("SSH-2.0-", StringComparison.Ordinal))
        {
            int read = await ssl.ReadAsync(buffer, cts.Token);
            if (read == 0) break;
            response.Write(buffer, 0, read);
        }
        Require(Encoding.ASCII.GetString(response.ToArray()).Contains("SSH-2.0-", StringComparison.Ordinal),
            "SSH banner is served over TLS");
    }

    private async Task UdpGatewayFrameAsync()
    {
        await using var echo = new UdpEchoServer();
        echo.Start();

        await using var gateway = new UdpGatewayService(port: 0, dnsServer: "1.1.1.1");
        await gateway.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, gateway.BoundPort);
        await using var stream = client.GetStream();

        byte[] keepAlive = [0x03, 0x00, 0x01, 0x00, 0x01];
        await stream.WriteAsync(keepAlive);

        const int conId = 0x1234;
        byte[] payload = Encoding.ASCII.GetBytes("udp-ping");
        byte[] frame = BuildUdpFrame(0, conId, IPAddress.Loopback, echo.Port, payload);
        await stream.WriteAsync(frame);
        await stream.FlushAsync();

        byte[] reply = await ReadUdpReplyAsync(stream);
        int replyConId = (reply[1] << 8) | reply[2];
        Require(replyConId == conId, "reply carries the same connection id");
        string text = Encoding.ASCII.GetString(reply, 9, reply.Length - 9);
        Require(text == "udp-ping", $"UDP payload round-trip returned '{text}'");
        Require(gateway.Stats.PacketsUp >= 1 && gateway.Stats.PacketsDown >= 1,
            "UDP packet counters increment");
    }

    private async Task UdpGatewayDnsOverrideAsync()
    {
        await using var dns = new UdpEchoServer();
        dns.Start();

        await using var gateway = new UdpGatewayService(
            port: 0, dnsServer: $"127.0.0.1:{dns.Port}");
        await gateway.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, gateway.BoundPort);
        await using var stream = client.GetStream();

        const byte flagDns = 4;
        const int conId = 0x4321;
        byte[] request = BuildUdpFrame(flagDns, conId, IPAddress.Parse("192.168.1.1"), 53,
            Encoding.ASCII.GetBytes("dns-query"));
        await stream.WriteAsync(request);
        await stream.FlushAsync();

        byte[] reply = await ReadUdpReplyAsync(stream);
        Require((reply[0] & flagDns) == 0, "DNS flag is not echoed back");
        Require(Encoding.ASCII.GetString(reply, 9, reply.Length - 9) == "dns-query",
            "DNS override payload reached the configured DNS server");
        Require(reply.Length >= 9 + 4 + 2, "reply keeps the original DNS endpoint");
        int reportedPort = (reply[7] << 8) | reply[8];
        Require(reportedPort == 53, "reply reports the original DNS port");
    }

    private async Task UdpGatewayRejectsLoopTargetsAsync()
    {
        var logs = new List<TunnelLogEntry>();
        await using var gateway = new UdpGatewayService(port: 0, dnsServer: "1.1.1.1");
        gateway.LogReceived += (_, entry) => logs.Add(entry);
        await gateway.StartAsync();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, gateway.BoundPort);
        await using var stream = client.GetStream();

        foreach (int port in new[] { TunnelEndpoint.Port, UdpGatewayService.DefaultPort })
        {
            byte[] frame = BuildUdpFrame(0, 0x0055, IPAddress.Loopback, port,
                Encoding.ASCII.GetBytes("loop"));
            await stream.WriteAsync(frame);
        }
        await stream.FlushAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        int read = 0;
        byte[] buffer = new byte[16];
        try { read = await stream.ReadAsync(buffer, cts.Token); }
        catch (OperationCanceledException) { }
        Require(read == 0, "no reply is sent for loopback tunnel targets");
        Require(logs.Count(l => l.Message.Contains("rejected a loopback target",
                    StringComparison.OrdinalIgnoreCase)) >= 2,
            "both loopback targets are logged");
    }

    private async Task DirectTcpipToGatewayAsync()
    {
        await using var server = new TunnelServer();
        var credential = CredentialGenerator.Create();
        var snapshot = await server.StartAsync(NewOptions(credential, port: 31022));
        Require(snapshot.UdpGatewayActive && snapshot.UdpGatewayPort > 0,
            "UDP gateway starts with the SSH server");

        await using var client = await ConnectClientAsync(server, credential);
        await using var stream = await client.Session.StreamToRemotePortAsync(
            "127.0.0.1", snapshot.UdpGatewayPort);
        byte[] keepAlive = [0x03, 0x00, 0x07, 0x00, 0x01];
        await stream.WriteAsync(keepAlive);
        await stream.FlushAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (server.GetSnapshot().UdpGatewayActive && !cts.IsCancellationRequested)
        {
            var udp = server.GetSnapshot();
            if (udp.UdpGatewayPort == snapshot.UdpGatewayPort) break;
            await Task.Delay(50, cts.Token);
        }
        Require(server.GetSnapshot().UdpGatewayActive, "gateway stayed up through direct-tcpip");
    }

    private async Task CredentialStabilityAsync()
    {
        var credential = CredentialGenerator.Create();
        await using var server = new TunnelServer();
        await server.StartAsync(NewOptions(credential, port: 32022));
        await using (var first = await ConnectClientAsync(server, credential))
        {
            Require(first.Session.IsConnected, "first start accepted the credential");
        }
        await server.StopAsync();
        await server.StartAsync(NewOptions(credential, port: 32022));
        await using var second = await ConnectClientAsync(server, credential);
        Require(second.Session.IsConnected, "restart accepted the same credential");
    }

    private static Task OutboundDetectionAsync()
    {
        var outbound = OutboundRouting.Detect();
        Require(!string.IsNullOrWhiteSpace(outbound.Name), "an outbound interface is reported");
        Require(!string.IsNullOrWhiteSpace(outbound.DnsServer), "a DNS server is reported");
        return Task.CompletedTask;
    }

    private static async Task DnsResolverBasicsAsync()
    {
        var logs = new List<TunnelLogEntry>();
        var resolver = new DnsResolver(["127.0.0.1:1"], log: logs.Add);

        IPAddress[] literal = await resolver.ResolveAsync("10.20.30.40");
        Require(literal.Length == 1 && literal[0].ToString() == "10.20.30.40", "IPv4 literal passes through");

        IPAddress[] loopback = await resolver.ResolveAsync("localhost");
        Require(loopback.Contains(IPAddress.Loopback), "localhost resolves without a DNS query");
    }

    private async Task OutboundConnectorAsync()
    {
        await using var echo = new LoopbackEchoServer();
        echo.Start();

        var logs = new List<TunnelLogEntry>();
        var resolver = new DnsResolver(["127.0.0.1:1"], log: logs.Add);
        var connector = new OutboundConnector(
            new OutboundInterface("test", string.Empty, "1.1.1.1"), resolver, logs.Add);

        using (OutboundConnection connection = await connector.ConnectAsync("localhost", echo.Port)
                   .WaitAsync(TimeSpan.FromSeconds(10)))
        {
            Require(connection.RemoteEndPoint.Port == echo.Port, "connector dialled the requested port");
            Require(connection.LocalEndPoint is not null, "connector reports its local endpoint");
            await using NetworkStream stream = connection.Client.GetStream();
            byte[] payload = Encoding.UTF8.GetBytes("connector\n");
            await stream.WriteAsync(payload);
            await stream.FlushAsync();

            byte[] buffer = new byte[64];
            int read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Require(Encoding.UTF8.GetString(buffer, 0, read) == "echo:connector\n",
                "connector stream round-trips a line");
        }

        Require(logs.Any(l => l.Message.Contains("Outbound TCP", StringComparison.Ordinal)),
            "outbound connect is logged");
    }

    private async Task BoundConnectorNeverUsesVpnRouteAsync()
    {
        var logs = new List<TunnelLogEntry>();
        var resolver = new DnsResolver(["127.0.0.1:1"], log: logs.Add);
        var connector = new OutboundConnector(
            new OutboundInterface("manual-nic", "192.0.2.1", "1.1.1.1", 1), resolver, logs.Add);

        bool failed = false;
        try
        {
            await connector.ConnectAsync("192.0.2.2", 9).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (IOException)
        {
            failed = true;
        }

        Require(failed, "an explicit NIC must fail the channel instead of using the system route");
        Require(!logs.Any(l => l.Message.Contains("automatic route", StringComparison.OrdinalIgnoreCase)),
            "an explicit NIC must never fall back to the VPN/default route");
    }

    private Task OutboundRoutingSelectionAsync()
    {
        IReadOnlyList<OutboundInterface> interfaces = OutboundRouting.ListInterfaces(includeVirtual: true);
        OutboundInterface selected = OutboundRouting.Detect();
        if (interfaces.Count == 0)
        {
            Require(selected.IsAutomatic, "no interfaces should fall back to automatic");
            return Task.CompletedTask;
        }

        bool hasPhysical = interfaces.Any(i => !OutboundRouting.IsVirtualName(i.Name));
        if (hasPhysical)
        {
            Require(!OutboundRouting.IsVirtualName(selected.Name),
                $"auto-detection selected virtual adapter '{selected.Name}'");
        }

        return Task.CompletedTask;
    }

    private async Task DirectTcpIpFailureIsolationAsync()
    {
        await using var echo = new LoopbackEchoServer();
        echo.Start();

        // A non-loopback target goes through OutboundConnector. A closed port on the
        // selected NIC fails immediately and must not damage the parent SSH session.
        OutboundInterface outbound = OutboundRouting.Detect();
        if (outbound.LocalAddress is null) return;

        var dead = new TcpListener(outbound.LocalAddress, 0);
        dead.Start();
        int deadPort = ((System.Net.IPEndPoint)dead.LocalEndpoint).Port;
        dead.Stop();

        await using var server = new TunnelServer();
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 0)).WaitAsync(TimeSpan.FromSeconds(10));

        await using var client = await ConnectClientAsync(server, credential)
            .WaitAsync(TimeSpan.FromSeconds(10));

        try
        {
            await using var bad = await client.Session
                .StreamToRemotePortAsync(outbound.IPv4, deadPort)
                .WaitAsync(TimeSpan.FromSeconds(20));
            byte[] probeBuf = new byte[1];
            int read = await bad.ReadAsync(probeBuf).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Require(read == 0, "failed direct-tcpip should not deliver payload");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            // Channel open failure is expected; the session must survive below.
        }

        await using var good = await client.Session
            .StreamToRemotePortAsync("127.0.0.1", echo.Port)
            .WaitAsync(TimeSpan.FromSeconds(10));
        byte[] payload = Encoding.ASCII.GetBytes("ok-after-failure\n");
        await good.WriteAsync(payload).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        await good.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

        using var memory = new MemoryStream();
        byte[] buffer = new byte[64];
        string expected = "echo:ok-after-failure\n";
        while (memory.Length < expected.Length)
        {
            int read = await good.ReadAsync(buffer.AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            if (read == 0) break;
            memory.Write(buffer, 0, read);
        }

        string response = Encoding.ASCII.GetString(memory.ToArray());
        Require(response.StartsWith(expected, StringComparison.Ordinal),
            $"SSH session did not survive failed direct-tcpip channel (got '{response}')");
    }

    private async Task LiveAppInternetAsync()
    {
        string? account = Environment.GetEnvironmentVariable("TUNNELDESK_LIVE_ACCOUNT");
        if (string.IsNullOrWhiteSpace(account)) return;

        var uri = new Uri(account);
        string userInfo = Uri.UnescapeDataString(uri.UserInfo);
        int separator = userInfo.IndexOf(':');
        Require(separator > 0, "live account must contain username and password");
        string userName = userInfo[..separator];
        string password = userInfo[(separator + 1)..];

        var config = new SshSessionConfiguration();
        config.AddService(typeof(PortForwardingService));
        var trace = new TraceSource("TunnelDesk.LiveCheck", SourceLevels.Off);
        var client = new SshClient(config, trace);
        var session = await client
            .OpenSessionAsync(uri.Host, uri.Port)
            .WaitAsync(TimeSpan.FromSeconds(10));
        session.Authenticating += (_, e) =>
        {
            if (e.AuthenticationType == SshAuthenticationType.ServerPublicKey)
            {
                e.AuthenticationTask = Task.FromResult<ClaimsPrincipal?>(
                    new ClaimsPrincipal(new ClaimsIdentity()));
            }
        };

        bool accepted = await session.AuthenticateAsync((userName, password))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Require(accepted, "live app rejected the account from its own log");

        await using var live = new TestClient(client, session, null!);
        await using var stream = await live.Session
            .StreamToRemotePortAsync("example.com", 80)
            .WaitAsync(TimeSpan.FromSeconds(20));
        byte[] request = Encoding.ASCII.GetBytes("GET / HTTP/1.0\r\nHost: example.com\r\n\r\n");
        await stream.WriteAsync(request).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await stream.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10));

        using var memory = new MemoryStream();
        byte[] buffer = new byte[512];
        while (memory.Length < 16)
        {
            int read = await stream.ReadAsync(buffer.AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(20));
            if (read == 0) break;
            memory.Write(buffer, 0, read);
        }

        string response = Encoding.ASCII.GetString(memory.ToArray());
        Require(response.StartsWith("HTTP/1.", StringComparison.Ordinal),
            $"live app did not reach the internet (got '{response}')");
    }

    private async Task InternetForwardAsync()
    {
        if (Environment.GetEnvironmentVariable("TUNNELDESK_NET_TEST") != "1") return;

        await using var server = new TunnelServer();
        var logs = new List<TunnelLogEntry>();
        server.LogReceived += (_, entry) => logs.Add(entry);
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 34022));
        await using var client = await ConnectClientAsync(server, credential);

        await using var stream = await client.Session
            .StreamToRemotePortAsync("example.com", 80)
            .WaitAsync(TimeSpan.FromSeconds(20));
        byte[] request = Encoding.ASCII.GetBytes("GET / HTTP/1.0\r\nHost: example.com\r\n\r\n");
        await stream.WriteAsync(request);
        await stream.FlushAsync();

        byte[] buffer = new byte[512];
        int read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(20));
        string response = Encoding.ASCII.GetString(buffer, 0, read);
        Require(response.StartsWith("HTTP/1.", StringComparison.Ordinal),
            $"internet response started with '{response[..Math.Min(24, response.Length)]}'");
        Require(logs.Any(l => l.Message.StartsWith("DNS example.com", StringComparison.Ordinal)),
            "server-side DNS resolution is logged");
    }

    private async Task AbruptDisconnectAsync()
    {
        await using var server = new TunnelServer();
        var sshLogs = new List<TunnelLogEntry>();
        server.LogReceived += (_, entry) => sshLogs.Add(entry);
        var credential = CredentialGenerator.Create();
        await server.StartAsync(NewOptions(credential, port: 33022));

        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, 33022);
            byte[] banner = Encoding.ASCII.GetBytes("SSH-2.0-TunnelDeskProbe\r\n");
            await client.GetStream().WriteAsync(banner);
            await client.GetStream().FlushAsync();
        }

        await using var gateway = new UdpGatewayService(port: 0, dnsServer: "1.1.1.1");
        var udpLogs = new List<TunnelLogEntry>();
        gateway.LogReceived += (_, entry) => udpLogs.Add(entry);
        await gateway.StartAsync();
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, gateway.BoundPort);
        }

        await Task.Delay(300);
        await server.StopAsync();

        Require(!sshLogs.Any(l => l.Severity == TunnelLogSeverity.Error),
            "abrupt SSH disconnect is not logged as an error");
        Require(!udpLogs.Any(l => l.Severity is TunnelLogSeverity.Warning or TunnelLogSeverity.Error),
            "abrupt UDP disconnect is not logged as a warning or error");
    }

    private static byte[] BuildUdpFrame(
        byte flags, int conId, IPAddress address, int port, byte[] payload)
    {
        int addressLength = address.AddressFamily == AddressFamily.InterNetworkV6 ? 16 : 4;
        int total = 3 + addressLength + 2 + payload.Length;
        byte[] frame = new byte[2 + total];
        frame[0] = (byte)(total & 0xFF);
        frame[1] = (byte)(total >> 8);
        frame[2] = flags;
        frame[3] = (byte)(conId >> 8);
        frame[4] = (byte)(conId & 0xFF);
        byte[] ip = address.GetAddressBytes();
        Array.Copy(ip, 0, frame, 5, ip.Length);
        int portOffset = 5 + ip.Length;
        frame[portOffset] = (byte)(port >> 8);
        frame[portOffset + 1] = (byte)(port & 0xFF);
        Array.Copy(payload, 0, frame, portOffset + 2, payload.Length);
        return frame;
    }

    private static async Task<byte[]> ReadUdpReplyAsync(Stream stream)
    {
        byte[] header = new byte[2];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Require(await ReadExactAsync(stream, header, cts.Token), "gateway sent a reply frame");
        int length = header[0] | (header[1] << 8);
        byte[] reply = new byte[length];
        Require(await ReadExactAsync(stream, reply, cts.Token), "full reply frame received");
        return reply;
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset), token);
            if (read == 0) return false;
            offset += read;
        }
        return true;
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
        HostKeyPath = Path.Combine(NewTempDir(), "hostkey.pem"),
        UdpGatewayPort = 0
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

    private sealed class UdpEchoServer : IAsyncDisposable
    {
        private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        private readonly CancellationTokenSource _cts = new();

        public int Port { get; private set; }

        public void Start()
        {
            _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            Port = ((IPEndPoint)_socket.LocalEndPoint!).Port;
            _ = Task.Run(Loop, CancellationToken.None);
        }

        private void Loop()
        {
            byte[] buffer = new byte[65536];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    int read = _socket.ReceiveFrom(buffer, ref from);
                    _socket.SendTo(buffer.AsSpan(0, read), SocketFlags.None, from);
                }
                catch (SocketException) { break; }
                catch (ObjectDisposedException) { break; }
            }
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _socket.Close(); } catch (SocketException) { }
            _cts.Dispose();
            return ValueTask.CompletedTask;
        }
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
