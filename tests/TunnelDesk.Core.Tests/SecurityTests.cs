using System.Net.Sockets;
using System.Text;
using TunnelDesk.Core.Security;
using TunnelDesk.Core.Ssh;

namespace TunnelDesk.Core.Tests;

internal static class SecurityTests
{
    public static Task CredentialGeneratorAsync()
    {
        var first = CredentialGenerator.Create();
        var second = CredentialGenerator.Create();
        TestAssert.Equal("tunneldesk", first.Username, "Username should be stable for display.");
        TestAssert.True(first.Password.Length >= 24, "Password should be long.");
        TestAssert.True(first.Password != second.Password, "Two generated passwords should differ.");
        TestAssert.True(first.Password.All(char.IsLetterOrDigit), "Password should be copy/paste friendly.");
        return Task.CompletedTask;
    }

    public static async Task OversizedFrameRejectedAsync()
    {
        await using var server = await TestInfrastructure.StartServerAsync().ConfigureAwait(false);
        using var client = new TcpClient();
        await client.ConnectAsync(server.Endpoint).ConfigureAwait(false);
        var stream = client.GetStream();
        _ = await ReadLineAsync(stream).ConfigureAwait(false);
        await WriteLineAsync(stream, SshProtocol.ServerIdentification).ConfigureAwait(false);
        await WriteLineAsync(stream, $"AUTH {Convert.ToBase64String(Encoding.UTF8.GetBytes("tester"))} {Convert.ToBase64String(Encoding.UTF8.GetBytes("correct-password"))}").ConfigureAwait(false);
        TestAssert.Equal("AUTHOK", await ReadLineAsync(stream).ConfigureAwait(false), "Auth must complete first.");
        await WriteLineAsync(stream, "DATA missing 2000000").ConfigureAwait(false);
        var buffer = new byte[1];
        var read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        TestAssert.Equal(0, read, "Oversized payload should close the connection.");
    }

    private static async Task WriteLineAsync(NetworkStream stream, string line)
    {
        var bytes = Encoding.ASCII.GetBytes(line + "\n");
        await stream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (await stream.ReadAsync(one).ConfigureAwait(false) == 1)
        {
            if (one[0] == (byte)'\n')
            {
                return Encoding.ASCII.GetString(buffer.ToArray()).TrimEnd('\r');
            }

            buffer.Add(one[0]);
        }

        throw new EndOfStreamException();
    }
}
