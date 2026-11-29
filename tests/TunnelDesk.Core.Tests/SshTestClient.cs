using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TunnelDesk.Core.Ssh;

namespace TunnelDesk.Core.Tests;

internal sealed class SshTestClient : IAsyncDisposable
{
    private readonly TcpClient _client = new();
    private readonly ConcurrentDictionary<string, ChannelClient> _channels = new(StringComparer.Ordinal);
    private readonly IncomingQueue _incoming = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private NetworkStream? _stream;
    private Task? _reader;

    public string ServerIdentification { get; private set; } = string.Empty;

    public async Task ConnectAsync(IPEndPoint endpoint, string username = "tester", string password = "correct-password")
    {
        await _client.ConnectAsync(endpoint).ConfigureAwait(false);
        _stream = _client.GetStream();
        ServerIdentification = await ReadLineAsync(_stream, CancellationToken.None).ConfigureAwait(false);
        await WriteLineAsync(SshProtocol.ServerIdentification).ConfigureAwait(false);
        await WriteLineAsync($"AUTH {Encode(username)} {Encode(password)}").ConfigureAwait(false);
        var auth = await ReadLineAsync(_stream, CancellationToken.None).ConfigureAwait(false);
        if (auth != "AUTHOK")
        {
            throw new InvalidOperationException(auth);
        }

        _reader = Task.Run(ReadLoopAsync);
    }

    public async Task<string> ConnectExpectingFailureAsync(IPEndPoint endpoint, string username, string password)
    {
        await _client.ConnectAsync(endpoint).ConfigureAwait(false);
        _stream = _client.GetStream();
        ServerIdentification = await ReadLineAsync(_stream, CancellationToken.None).ConfigureAwait(false);
        await WriteLineAsync(SshProtocol.ServerIdentification).ConfigureAwait(false);
        await WriteLineAsync($"AUTH {Encode(username)} {Encode(password)}").ConfigureAwait(false);
        return await ReadLineAsync(_stream, CancellationToken.None).ConfigureAwait(false);
    }

    public async Task<ChannelClient> OpenDirectAsync(string host, int port)
    {
        var id = "c" + Guid.NewGuid().ToString("N")[..8];
        var channel = new ChannelClient(id, SendDataAsync, SendEofAsync, CloseAsync);
        _channels[id] = channel;
        await WriteLineAsync($"DIRECT {id} {host} {port}").ConfigureAwait(false);
        var response = await channel.Open.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        if (!response)
        {
            throw new InvalidOperationException(channel.FailureReason);
        }

        return channel;
    }

    public async Task<string> TryOpenDirectAsync(string host, int port)
    {
        var id = "c" + Guid.NewGuid().ToString("N")[..8];
        var channel = new ChannelClient(id, SendDataAsync, SendEofAsync, CloseAsync);
        _channels[id] = channel;
        await WriteLineAsync($"DIRECT {id} {host} {port}").ConfigureAwait(false);
        var response = await channel.Open.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        return response ? "OPEN" : channel.FailureReason;
    }

    public async Task<int> StartRemoteAsync(IPAddress bindAddress, int port)
    {
        await WriteLineAsync($"REMOTE {bindAddress} {port}").ConfigureAwait(false);
        while (true)
        {
            var line = await _incoming.ControlMessages.ReadAsync().ConfigureAwait(false);
            if (line.StartsWith("REMOTEOK ", StringComparison.Ordinal))
            {
                return int.Parse(line[9..]);
            }
        }
    }

    public async Task<bool> CancelRemoteAsync(int port)
    {
        await WriteLineAsync($"CANCEL {port}").ConfigureAwait(false);
        while (true)
        {
            var line = await _incoming.ControlMessages.ReadAsync().ConfigureAwait(false);
            if (line == $"CANCELOK {port}")
            {
                return true;
            }
            if (line == $"CANCELFAIL {port}")
            {
                return false;
            }
        }
    }

    public async Task<ChannelClient> AcceptIncomingAsync()
    {
        return await _incoming.IncomingChannels.ReadAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_stream is not null)
        {
            await WriteLineAsync("EXIT").ConfigureAwait(false);
        }

        _client.Dispose();
        if (_reader is not null)
        {
            await _reader.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
    }

    private async Task ReadLoopAsync()
    {
        var stream = _stream ?? throw new InvalidOperationException("Not connected.");
        try
        {
            while (true)
            {
                var line = await ReadLineAsync(stream, CancellationToken.None).ConfigureAwait(false);
                var parts = line.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0)
                {
                    continue;
                }

                if (parts[0] == "OPEN" && parts.Length == 2 && _channels.TryGetValue(parts[1], out var opened))
                {
                    opened.Open.TrySetResult(true);
                }
                else if (parts[0] == "FAIL" && parts.Length >= 3 && _channels.TryGetValue(parts[1], out var failed))
                {
                    failed.FailureReason = parts[2];
                    failed.Open.TrySetResult(false);
                }
                else if (parts[0] == "DATA" && parts.Length == 3 && int.TryParse(parts[2], out var length) && _channels.TryGetValue(parts[1], out var dataChannel))
                {
                    var payload = new byte[length];
                    await ReadExactAsync(stream, payload, CancellationToken.None).ConfigureAwait(false);
                    await dataChannel.ReceiveAsync(payload).ConfigureAwait(false);
                }
                else if (parts[0] == "EOF" && parts.Length == 2 && _channels.TryGetValue(parts[1], out var eofChannel))
                {
                    eofChannel.MarkEof();
                }
                else if (parts[0] == "INCOMING" && parts.Length >= 2)
                {
                    var channel = new ChannelClient(parts[1], SendDataAsync, SendEofAsync, CloseAsync);
                    channel.Open.TrySetResult(true);
                    _channels[parts[1]] = channel;
                    _incoming.IncomingChannels.Write(channel);
                }
                else
                {
                    _incoming.ControlMessages.Write(line);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or EndOfStreamException)
        {
        }
    }

    private async Task SendDataAsync(string id, byte[] payload)
    {
        await WriteLineAsync($"DATA {id} {payload.Length}").ConfigureAwait(false);
        await WriteRawAsync(payload).ConfigureAwait(false);
    }

    private Task SendEofAsync(string id) => WriteLineAsync($"EOF {id}");
    private Task CloseAsync(string id) => WriteLineAsync($"CLOSE {id}");

    private async Task WriteLineAsync(string line)
    {
        var stream = _stream ?? throw new InvalidOperationException("Not connected.");
        var bytes = Encoding.ASCII.GetBytes(line + "\n");
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(bytes).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task WriteRawAsync(byte[] payload)
    {
        var stream = _stream ?? throw new InvalidOperationException("Not connected.");
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(payload).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            if (one[0] == (byte)'\n')
            {
                return Encoding.ASCII.GetString(buffer.ToArray()).TrimEnd('\r');
            }

            buffer.Add(one[0]);
        }
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] payload, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < payload.Length)
        {
            var read = await stream.ReadAsync(payload.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            offset += read;
        }
    }

    private static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private sealed class Channel<T>
    {
        private readonly System.Threading.Channels.Channel<T> _channel = System.Threading.Channels.Channel.CreateUnbounded<T>();

        public void Write(T item) => _channel.Writer.TryWrite(item);
        public ValueTask<T> ReadAsync() => _channel.Reader.ReadAsync();
    }

    private sealed class IncomingQueue
    {
        public Channel<string> ControlMessages { get; } = new();
        public ChannelClientQueue IncomingChannels { get; } = new();
    }

    private sealed class ChannelClientQueue
    {
        private readonly System.Threading.Channels.Channel<ChannelClient> _channel = System.Threading.Channels.Channel.CreateUnbounded<ChannelClient>();
        public void Write(ChannelClient item) => _channel.Writer.TryWrite(item);
        public ValueTask<ChannelClient> ReadAsync() => _channel.Reader.ReadAsync();
    }
}

internal sealed class ChannelClient
{
    private readonly Func<string, byte[], Task> _sendData;
    private readonly Func<string, Task> _sendEof;
    private readonly Func<string, Task> _close;
    private readonly System.Threading.Channels.Channel<byte[]> _received = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
    private readonly TaskCompletionSource<bool> _eof = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ChannelClient(string id, Func<string, byte[], Task> sendData, Func<string, Task> sendEof, Func<string, Task> close)
    {
        Id = id;
        _sendData = sendData;
        _sendEof = sendEof;
        _close = close;
    }

    public string Id { get; }
    public TaskCompletionSource<bool> Open { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string FailureReason { get; set; } = "failed";

    public Task SendAsync(string text) => SendAsync(Encoding.UTF8.GetBytes(text));
    public Task SendAsync(byte[] payload) => _sendData(Id, payload);
    public Task SendEofAsync() => _sendEof(Id);
    public Task CloseAsync() => _close(Id);
    public Task ReceiveAsync(byte[] payload) => _received.Writer.WriteAsync(payload).AsTask();
    public void MarkEof() => _eof.TrySetResult(true);
    public async Task<string> ReadTextAsync() => Encoding.UTF8.GetString(await _received.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false));
    public Task WaitForEofAsync() => _eof.Task.WaitAsync(TimeSpan.FromSeconds(5));
}
