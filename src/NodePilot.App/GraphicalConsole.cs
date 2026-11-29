using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NodePilot.App;

internal sealed class GraphicalConsole(ConsoleWire wire)
{
    private const int Raw = 0;
    private const int CopyRect = 1;
    private const int Hextile = 5;
    private const int DesktopSize = -223;
    private const int ExtendedKeyEvent = -258;
    private int extendedKeys;
    private int width;
    private int height;
    private byte[] pixels = [];

    public bool SupportsScanCodes => Volatile.Read(ref extendedKeys) != 0;

    public void Key(uint symbol, bool pressed, uint scanCode = 0)
    {
        if (scanCode != 0 && SupportsScanCodes)
        {
            var extended = new byte[12];
            extended[0] = 255;
            extended[3] = pressed ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt32BigEndian(extended.AsSpan(4), symbol);
            BinaryPrimitives.WriteUInt32BigEndian(extended.AsSpan(8), scanCode);
            wire.Send(extended);
            return;
        }
        var message = new byte[8];
        message[0] = 4;
        message[1] = pressed ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), symbol);
        wire.Send(message);
    }

    public void Pointer(byte buttons, ushort x, ushort y)
    {
        var message = new byte[6];
        message[0] = 5;
        message[1] = buttons;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), x);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), y);
        wire.Send(message);
    }

    public async Task ReadAsync(string password, Func<int, int, byte[], Task> render, CancellationToken cancellationToken)
    {
        using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            handshake.CancelAfter(TimeSpan.FromSeconds(12));
            await NegotiateAsync(password, handshake.Token).ConfigureAwait(false);
        }
        UpdateRequested(incremental: false);
        var header = new byte[1];
        while (await wire.ReadAsync(header, cancellationToken).ConfigureAwait(false) != 0)
        {
            switch (header[0])
            {
                case 0:
                    var (changed, resized) = await UpdateAsync(cancellationToken).ConfigureAwait(false);
                    if (!changed) break;
                    await render(width, height, pixels).ConfigureAwait(false);
                    UpdateRequested(incremental: !resized);
                    break;
                case 2: break; // Bell.
                case 3:
                    var clipboardHeader = await wire.ReadBytesAsync(7, cancellationToken).ConfigureAwait(false);
                    var size = BinaryPrimitives.ReadUInt32BigEndian(clipboardHeader.AsSpan(3));
                    if (size > 1024 * 1024) throw new IOException("Le presse-papiers VNC dépasse la taille autorisée.");
                    await wire.ReadBytesAsync((int)size, cancellationToken).ConfigureAwait(false);
                    break;
                default: throw new IOException("Message VNC inconnu.");
            }
        }
    }

    private async Task NegotiateAsync(string password, CancellationToken cancellationToken)
    {
        var banner = Encoding.ASCII.GetString(await wire.ReadBytesAsync(12, cancellationToken).ConfigureAwait(false));
        var legacy = banner == "RFB 003.003\n";
        var modern = banner == "RFB 003.008\n";
        if (!legacy && !modern && banner != "RFB 003.007\n")
            throw new IOException("Version VNC non reconnue.");
        wire.Send(Encoding.ASCII.GetBytes(banner));

        byte[] offered;
        if (legacy)
        {
            var mode = BinaryPrimitives.ReadUInt32BigEndian(await wire.ReadBytesAsync(4, cancellationToken).ConfigureAwait(false));
            offered = mode is 1 or 2 ? [(byte)mode] : [];
        }
        else
        {
            var count = (await wire.ReadBytesAsync(1, cancellationToken).ConfigureAwait(false))[0];
            offered = await wire.ReadBytesAsync(count, cancellationToken).ConfigureAwait(false);
        }
        var security = offered.Contains((byte)2) ? (byte)2 : offered.Contains((byte)1) ? (byte)1 : (byte)0;
        if (security == 0) throw new IOException("Le serveur ne propose pas d’authentification VNC compatible.");
        if (!legacy) wire.Send([security]);
        if (security == 2)
        {
            var challenge = await wire.ReadBytesAsync(16, cancellationToken).ConfigureAwait(false);
            wire.Send(AnswerChallenge(password, challenge));
        }
        if (security == 2 || modern)
        {
            var result = BinaryPrimitives.ReadUInt32BigEndian(await wire.ReadBytesAsync(4, cancellationToken).ConfigureAwait(false));
            if (result != 0) throw new IOException("Proxmox a refusé le mot de passe temporaire VNC de cette console.");
        }
        wire.Send([1]); // Share the display with other consoles.
        var server = await wire.ReadBytesAsync(24, cancellationToken).ConfigureAwait(false);
        var nameLength = BinaryPrimitives.ReadUInt32BigEndian(server.AsSpan(20));
        if (nameLength > 64 * 1024) throw new IOException("Nom d’écran VNC invalide.");
        Resize(Number(server, 0), Number(server, 2));
        await wire.ReadBytesAsync((int)nameLength, cancellationToken).ConfigureAwait(false);
        wire.Send([0, 0, 0, 0, 32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0]);

        int[] encodings = [CopyRect, Hextile, Raw, DesktopSize, ExtendedKeyEvent];
        var request = new byte[4 + encodings.Length * 4];
        request[0] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), (ushort)encodings.Length);
        for (var i = 0; i < encodings.Length; i++)
            BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(4 + i * 4), encodings[i]);
        wire.Send(request);
    }

    internal static byte[] AnswerChallenge(string password, byte[] challenge)
    {
        var key = new byte[8];
        for (var i = 0; i < Math.Min(key.Length, password.Length); i++)
        {
            var character = (byte)password[i];
            for (var bit = 0; bit < 8; bit++)
                key[i] = (byte)((key[i] << 1) | ((character >> bit) & 1));
        }
        try
        {
            // RFB's legacy challenge is carried inside the authenticated TLS tunnel.
            using var des = DES.Create();
            des.Key = key;
            return des.EncryptEcb(challenge, PaddingMode.None);
        }
        catch (CryptographicException) { throw new IOException("Mot de passe VNC temporaire incompatible."); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private void Resize(int columns, int lines)
    {
        if (columns is < 1 or > 7680 || lines is < 1 or > 4320 || columns * lines > 16_777_216)
            throw new IOException("Dimensions de l’écran distant non prises en charge.");
        width = columns;
        height = lines;
        pixels = new byte[width * height * 4];
    }

    private void UpdateRequested(bool incremental)
    {
        var message = new byte[10];
        message[0] = 3;
        message[1] = incremental ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(6), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(8), (ushort)height);
        wire.Send(message);
    }

    private async Task<(bool Changed, bool Resized)> UpdateAsync(CancellationToken cancellationToken)
    {
        var count = Number(await wire.ReadBytesAsync(3, cancellationToken).ConfigureAwait(false), 1);
        var resized = false;
        var changed = false;
        for (var i = 0; i < count; i++)
        {
            var descriptor = await wire.ReadBytesAsync(12, cancellationToken).ConfigureAwait(false);
            var rect = new Region(Number(descriptor, 0), Number(descriptor, 2), Number(descriptor, 4), Number(descriptor, 6));
            var encoding = BinaryPrimitives.ReadInt32BigEndian(descriptor.AsSpan(8));
            if (encoding == ExtendedKeyEvent)
            {
                Volatile.Write(ref extendedKeys, 1);
                continue;
            }
            changed = true;
            if (encoding == DesktopSize)
            {
                Resize(rect.Width, rect.Height);
                resized = true;
                continue;
            }
            Validate(rect);
            switch (encoding)
            {
                case Raw: await RawAsync(rect, cancellationToken).ConfigureAwait(false); break;
                case CopyRect:
                    var source = await wire.ReadBytesAsync(4, cancellationToken).ConfigureAwait(false);
                    Copy(rect, Number(source, 0), Number(source, 2));
                    break;
                case Hextile: await HextileAsync(rect, cancellationToken).ConfigureAwait(false); break;
                default: throw new IOException("Encodage VNC inconnu.");
            }
        }
        return (changed, resized);
    }

    private void Validate(Region rect)
    {
        if (rect.X + rect.Width > width || rect.Y + rect.Height > height || rect.Width == 0 || rect.Height == 0)
            throw new IOException("Le serveur a envoyé une zone d’écran VNC invalide.");
    }

    private async Task RawAsync(Region rect, CancellationToken cancellationToken)
    {
        for (var line = rect.Y; line < rect.Y + rect.Height; line++)
            await wire.ReadExactlyAsync(pixels.AsMemory(Pixel(rect.X, line), rect.Width * 4), cancellationToken).ConfigureAwait(false);
    }

    private void Copy(Region rect, int x, int y)
    {
        Validate(new Region(x, y, rect.Width, rect.Height));
        for (var i = 0; i < rect.Height; i++)
        {
            var line = rect.Y > y ? rect.Height - 1 - i : i;
            Array.Copy(pixels, Pixel(x, y + line), pixels, Pixel(rect.X, rect.Y + line), rect.Width * 4);
        }
    }

    private async Task HextileAsync(Region rect, CancellationToken cancellationToken)
    {
        var background = 0;
        var foreground = 0;
        var item = new byte[6];
        for (var y = rect.Y; y < rect.Y + rect.Height; y += 16)
        for (var x = rect.X; x < rect.X + rect.Width; x += 16)
        {
            var tile = new Region(x, y, Math.Min(16, rect.X + rect.Width - x), Math.Min(16, rect.Y + rect.Height - y));
            await wire.ReadExactlyAsync(item.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            var flags = item[0];
            if ((flags & ~31) != 0) throw new IOException("Tuile VNC invalide.");
            if ((flags & 1) != 0)
            {
                await RawAsync(tile, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if ((flags & 2) != 0) background = await ColorAsync().ConfigureAwait(false);
            if ((flags & 4) != 0) foreground = await ColorAsync().ConfigureAwait(false);
            Fill(tile, background);
            if ((flags & 8) == 0) continue;
            await wire.ReadExactlyAsync(item.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            var count = item[0];
            for (var i = 0; i < count; i++)
            {
                var color = (flags & 16) != 0 ? await ColorAsync().ConfigureAwait(false) : foreground;
                await wire.ReadExactlyAsync(item.AsMemory(0, 2), cancellationToken).ConfigureAwait(false);
                var patch = new Region(x + (item[0] >> 4), y + (item[0] & 15), (item[1] >> 4) + 1, (item[1] & 15) + 1);
                if (patch.X + patch.Width > x + tile.Width || patch.Y + patch.Height > y + tile.Height)
                    throw new IOException("Sous-zone VNC invalide.");
                Fill(patch, color);
            }
        }

        async ValueTask<int> ColorAsync()
        {
            await wire.ReadExactlyAsync(item.AsMemory(0, 4), cancellationToken).ConfigureAwait(false);
            return BinaryPrimitives.ReadInt32LittleEndian(item);
        }
    }

    private void Fill(Region rect, int color)
    {
        for (var line = rect.Y; line < rect.Y + rect.Height; line++)
            System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(
                pixels.AsSpan(Pixel(rect.X, line), rect.Width * 4)).Fill(color);
    }

    private int Pixel(int x, int y) => (y * width + x) * 4;
    private static int Number(byte[] data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));
    private readonly record struct Region(int X, int Y, int Width, int Height);
}
