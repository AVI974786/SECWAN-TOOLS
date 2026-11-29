using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace NodePilot.App;

internal sealed class PseudoConsole : IDisposable
{
    private const uint ExtendedStartupInfo = 0x00080000;
    private readonly object gate = new();
    private readonly SafeWaitHandle process;
    private readonly FileStream input;
    private readonly FileStream output;
    private readonly Channel<byte[]> pending = Channel.CreateBounded<byte[]>(128);
    private nint console;
    private int disposed;

    private PseudoConsole(nint console, SafeWaitHandle process, SafeFileHandle input, SafeFileHandle output)
    {
        this.console = console;
        this.process = process;
        this.input = new FileStream(input, FileAccess.Write);
        this.output = new FileStream(output, FileAccess.Read);
        _ = Task.Run(WriteInputAsync);
    }

    public static PseudoConsole Start(ProcessStartInfo command, int columns, int rows)
    {
        if (!File.Exists(command.FileName)) throw new FileNotFoundException("Le client OpenSSH de Windows est introuvable.");
        if (!CreatePipe(out var readInput, out var writeInput, 0, 0)) throw LastError();
        using var consoleInput = readInput;
        using var clientInput = writeInput;
        if (!CreatePipe(out var readOutput, out var writeOutput, 0, 0)) throw LastError();
        using var clientOutput = readOutput;
        using var consoleOutput = writeOutput;
        var hr = CreatePseudoConsole(Size(columns, rows), consoleInput, consoleOutput, 0, out var handle);
        Marshal.ThrowExceptionForHR(hr);
        nint attributes = 0;
        var initialized = false;
        try
        {
            nuint bytes = 0;
            _ = InitializeProcThreadAttributeList(0, 1, 0, ref bytes);
            if (bytes == 0) throw LastError();
            attributes = Marshal.AllocHGlobal(checked((nint)bytes));
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref bytes)) throw LastError();
            initialized = true;
            if (!UpdateProcThreadAttribute(attributes, 0, 0x00020016, handle, (nuint)IntPtr.Size, 0, 0)) throw LastError();
            var start = new StartupInfoEx
            {
                StartupInfo = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfoEx>() },
                AttributeList = attributes
            };
            var arguments = new StringBuilder(Quote(command.FileName));
            foreach (var argument in command.ArgumentList) arguments.Append(' ').Append(Quote(argument));
            var workingDirectory = command.WorkingDirectory.Length == 0 ? null : command.WorkingDirectory;
            if (!CreateProcess(null, arguments, 0, 0, false,
                    ExtendedStartupInfo, 0, workingDirectory, ref start, out var launched))
                throw LastError();
            using var mainThread = new SafeWaitHandle(launched.Thread, ownsHandle: true);
            var launchedProcess = new SafeWaitHandle(launched.Process, ownsHandle: true);
            var inputStreamHandle = new SafeFileHandle(clientInput.DangerousGetHandle(), ownsHandle: true);
            var outputStreamHandle = new SafeFileHandle(clientOutput.DangerousGetHandle(), ownsHandle: true);
            clientInput.SetHandleAsInvalid();
            clientOutput.SetHandleAsInvalid();
            var result = new PseudoConsole(handle, launchedProcess, inputStreamHandle, outputStreamHandle);
            handle = 0;
            return result;
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(attributes);
            if (attributes != 0) Marshal.FreeHGlobal(attributes);
            if (handle != 0)
            {
                clientOutput.Dispose();
                ClosePseudoConsole(handle);
            }
        }
    }

    public async Task RunAsync(Func<string, Task> render)
    {
        var wait = Task.Run(() =>
        {
            _ = WaitForSingleObject(process, uint.MaxValue);
            ReleaseConsole();
        });
        try
        {
            using var reader = new StreamReader(output, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var buffer = new char[8192];
            int length;
            while ((length = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                await render(new string(buffer, 0, length)).ConfigureAwait(false);
        }
        catch (IOException) when (Volatile.Read(ref disposed) != 0) { }
        finally
        {
            // Close can wait for the output pipe. If the renderer stopped, releasing the pipe unblocks the console.
            output.Dispose();
            Dispose();
            await wait.ConfigureAwait(false);
            process.Dispose();
        }
    }

    private async Task WriteInputAsync()
    {
        try
        {
            await foreach (var bytes in pending.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await input.WriteAsync(bytes.AsMemory()).ConfigureAwait(false);
                await input.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (IOException) { }
        finally { input.Dispose(); }
    }

    public bool Send(string text) => pending.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

    public void Resize(int columns, int rows)
    {
        lock (gate)
            if (console != 0) _ = ResizePseudoConsole(console, Size(columns, rows));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        pending.Writer.TryComplete();
        if (!process.IsClosed && WaitForSingleObject(process, 0) == 258)
            _ = TerminateProcess(process, 1);
    }

    private void ReleaseConsole()
    {
        nint handle;
        lock (gate) { handle = console; console = 0; }
        if (handle != 0) ClosePseudoConsole(handle);
    }

    private static Win32Exception LastError() => new(Marshal.GetLastWin32Error());
    private static Coord Size(int columns, int rows) => new((short)columns, (short)rows);

    private static string Quote(string value)
    {
        if (value.Length != 0 && value.IndexOfAny([' ', '\t', '"']) < 0) return value;
        var quote = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in value)
        {
            if (c == '\\') { slashes++; continue; }
            quote.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            quote.Append(c);
            slashes = 0;
        }
        return quote.Append('\\', slashes * 2).Append('"').ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Coord(short x, short y)
    {
        public readonly short X = x;
        public readonly short Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public uint Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, ReservedSize;
        public nint ReservedBuffer, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, nint attributes, uint size);
    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(Coord size, SafeFileHandle read, SafeFileHandle write, uint flags, out nint console);
    [DllImport("kernel32.dll")]
    private static extern int ResizePseudoConsole(nint console, Coord size);
    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(nint console);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value, nuint size, nint previous, nint returned);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string? applicationName, StringBuilder commandLine, nint processAttributes, nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, nint environment, string? currentDirectory,
        ref StartupInfoEx startupInfo, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeWaitHandle objectHandle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeWaitHandle process, uint code);
}
