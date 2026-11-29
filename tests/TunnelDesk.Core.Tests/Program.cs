using TunnelDesk.Core.Tests;

var tests = new (string Name, Func<Task> Run)[]
{
    ("Protocol: identification and valid authentication", ProtocolTests.ValidAuthenticationAsync),
    ("Protocol: invalid authentication rejected", ProtocolTests.InvalidAuthenticationAsync),
    ("Security: credential generator produces bounded unbiased-looking token", SecurityTests.CredentialGeneratorAsync),
    ("Security: malformed oversized frame rejected", SecurityTests.OversizedFrameRejectedAsync),
    ("Forwarding: direct-tcpip echo over loopback", ForwardingTests.DirectForwardEchoAsync),
    ("Forwarding: loop prevention rejects recursive destination", ForwardingTests.LoopPreventionAsync),
    ("Forwarding: remote listener and cancel", ForwardingTests.RemoteForwardAndCancelAsync),
    ("Forwarding: half close propagates EOF and metrics/logs update", ForwardingTests.HalfCloseMetricsAndLogsAsync)
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        await run().ConfigureAwait(false);
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {ex}");
    }
}

Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
return failures == 0 ? 0 : 1;
