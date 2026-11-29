using System;
using System.Globalization;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace NodePilot.App;

internal sealed class ConsoleWire(WebSocket socket)
{
    private readonly byte[] incoming = new byte[64 * 1024];
    private int offset;
    private int available;
    private readonly Channel<(byte[] Payload, WebSocketMessageType Type)> outgoing =
        Channel.CreateBounded<(byte[], WebSocketMessageType)>(new BoundedChannelOptions(512) { SingleReader = true });

    public void Send(byte[] bytes, WebSocketMessageType type = WebSocketMessageType.Binary)
    {
        if (!outgoing.Writer.TryWrite((bytes, type))) socket.Abort();
    }

    public void SendText(string text) => Send(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text);

    public async Task RunAsync(Func<CancellationToken, Task> read, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var writing = WriteAsync(stop.Token);
        var reading = read(stop.Token);
        try { await await Task.WhenAny(reading, writing).ConfigureAwait(false); }
        finally
        {
            outgoing.Writer.TryComplete();
            await stop.CancelAsync().ConfigureAwait(false);
            try { await Task.WhenAll(reading, writing).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    private async Task WriteAsync(CancellationToken cancellationToken)
    {
        await foreach (var (bytes, type) in outgoing.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            await socket.SendAsync(bytes.AsMemory(), type, true, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<int> ReadAsync(Memory<byte> target, CancellationToken cancellationToken)
    {
        while (offset == available)
        {
            var part = await socket.ReceiveAsync(incoming.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (part.MessageType == WebSocketMessageType.Close) return 0;
            offset = 0;
            available = part.Count;
        }
        var count = Math.Min(available - offset, target.Length);
        incoming.AsMemory(offset, count).CopyTo(target);
        offset += count;
        return count;
    }

    public async ValueTask ReadExactlyAsync(Memory<byte> target, CancellationToken cancellationToken)
    {
        while (!target.IsEmpty)
        {
            var count = await ReadAsync(target, cancellationToken).ConfigureAwait(false);
            if (count == 0) throw new EndOfStreamException();
            target = target[count..];
        }
    }

    public async ValueTask<byte[]> ReadBytesAsync(int length, CancellationToken cancellationToken)
    {
        var bytes = new byte[length];
        await ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }
}

internal static class ContainerConsole
{
    public static void Input(ConsoleWire wire, string input) =>
        wire.SendText("0:" + Encoding.UTF8.GetByteCount(input).ToString(CultureInfo.InvariantCulture) + ":" + input);

    public static void Resize(ConsoleWire wire, int columns, int rows) =>
        wire.SendText(FormattableString.Invariant($"1:{columns}:{rows}:"));

    public static async Task ReadAsync(ConsoleWire wire, string user, string ticket, Func<Task> ready,
        Func<string, Task> append, CancellationToken cancellationToken)
    {
        wire.SendText($"{user}:{ticket}\n");
        using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            handshake.CancelAfter(TimeSpan.FromSeconds(12));
            var ack = await wire.ReadBytesAsync(2, handshake.Token).ConfigureAwait(false);
            if (ack[0] != 'O' || ack[1] != 'K') throw new IOException("Proxmox a refusé le ticket de console du conteneur.");
        }
        await ready().ConfigureAwait(false);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var ping = KeepAliveAsync(wire, stop.Token);
        try
        {
            var decoder = Encoding.UTF8.GetDecoder();
            var bytes = new byte[16384];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
            int length;
            while ((length = await wire.ReadAsync(bytes, stop.Token).ConfigureAwait(false)) != 0)
            {
                var count = decoder.GetChars(bytes.AsSpan(0, length), chars, flush: false);
                if (count > 0) await append(new string(chars, 0, count)).ConfigureAwait(false);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            try { await ping.ConfigureAwait(false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    private static async Task KeepAliveAsync(ConsoleWire wire, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false)) wire.SendText("2");
    }
}
