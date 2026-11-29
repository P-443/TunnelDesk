using TunnelDesk.Core.Ssh;

namespace TunnelDesk.Core.Tests;

internal static class ProtocolTests
{
    public static async Task ValidAuthenticationAsync()
    {
        await using var server = await TestInfrastructure.StartServerAsync().ConfigureAwait(false);
        await using var client = new SshTestClient();
        await client.ConnectAsync(server.Endpoint).ConfigureAwait(false);
        TestAssert.Equal(SshProtocol.ServerIdentification, client.ServerIdentification, "Server identification must match.");
    }

    public static async Task InvalidAuthenticationAsync()
    {
        await using var server = await TestInfrastructure.StartServerAsync().ConfigureAwait(false);
        await using var client = new SshTestClient();
        var result = await client.ConnectExpectingFailureAsync(server.Endpoint, "tester", "wrong").ConfigureAwait(false);
        TestAssert.Equal("AUTHFAIL", result, "Invalid password must be rejected.");
        TestAssert.True(server.Log.Snapshot().Any(item => item.Category == "authentication" && item.Severity == Core.Diagnostics.TunnelLogSeverity.Warning), "Authentication failure should be logged.");
    }
}
