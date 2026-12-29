using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NexusTun.Core;

// One connection per handoff. Both sides authenticate the peer process before
// accepting a signal. A lost helper closes the pipe instead of leaving a stale event.
internal sealed class UpdateChannel(PipeStream pipe) : IDisposable
{
    internal const byte Ready = 1, Go = 2, Healthy = 3, Committed = 4;
    private static string Name(Guid id) => "NexusTun-" + id.ToString("N");

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle, out uint pid);

    internal static UpdateChannel Listen(Guid id) => new(new NamedPipeServerStream(Name(id),
        PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance));

    internal static UpdateChannel Connect(Guid id, int expected)
    {
        var client = new NamedPipeClientStream(".", Name(id), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            client.Connect(15000);
            if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out var actual) || actual != expected)
                throw new IOException("Unexpected update server.");
            return new(client);
        }
        catch { client.Dispose(); throw; }
    }

    internal void Accept(Process child, int seconds)
    {
        var server = (NamedPipeServerStream)pipe;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var connection = server.WaitForConnectionAsync(limit.Token);
        while (!connection.IsCompleted)
        {
            if (child.WaitForExit(100)) throw new IOException($"Update process stopped ({child.ExitCode}).");
        }
        connection.GetAwaiter().GetResult();
        if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out var pid) || pid != child.Id || child.HasExited)
            throw new IOException("Unexpected update client.");
    }

    internal void Send(byte value) => pipe.WriteByte(value);

    internal void Expect(byte value, int seconds)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var buffer = new byte[1];
        try
        {
            if (pipe.ReadAsync(buffer.AsMemory(), limit.Token).AsTask().GetAwaiter().GetResult() != 1 || buffer[0] != value)
                throw new IOException("Update handshake interrupted.");
        }
        catch (OperationCanceledException) { throw new TimeoutException("Timed out waiting for the update process."); }
    }

    public void Dispose() => pipe.Dispose();
}
