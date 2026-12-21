using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Tarsnezet.Preview;

internal sealed class LocalChannel : IDisposable
{
    private static readonly Encoding encoding = new UTF8Encoding(false);
    private readonly CancellationTokenSource stopping = new();
    private readonly Task listener;

    public LocalChannel(string address, Func<string, Task<string>> handle)
    {
        listener = ListenAsync(address, handle, stopping.Token);
        if (listener.IsFaulted)
            listener.GetAwaiter().GetResult();
    }

    public static async Task<string> SendAsync(string address, string request, TimeSpan responseTimeout)
    {
        using var pipe = new NamedPipeClientStream(".", address, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(400);
        using var timeout = new CancellationTokenSource(responseTimeout);
        using var registration = timeout.Token.Register(pipe.Dispose);
        using var writer = new StreamWriter(pipe, encoding, 1024, true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, encoding, false, 1024, true);
        await writer.WriteLineAsync(request);
        return await reader.ReadLineAsync() ?? throw new IOException("A helyi kapcsolat válasz nélkül bezárult.");
    }

    private static async Task ListenAsync(string address, Func<string, Task<string>> handle, CancellationToken cancellation)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        while (!cancellation.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(address, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1024, 1024, security);
            try
            {
                await pipe.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                pipe.Dispose();
                break;
            }
            catch
            {
                pipe.Dispose();
                throw;
            }

            _ = ReplyAsync(pipe, handle, cancellation);
        }
    }

    private static async Task ReplyAsync(NamedPipeServerStream pipe, Func<string, Task<string>> handle, CancellationToken cancellation)
    {
        using (pipe)
        using (cancellation.Register(pipe.Dispose))
        {
            try
            {
                using var reader = new StreamReader(pipe, encoding, false, 1024, true);
                using var writer = new StreamWriter(pipe, encoding, 1024, true) { AutoFlush = true };
                var request = await reader.ReadLineAsync().ConfigureAwait(false);
                if (request is not null)
                    await writer.WriteLineAsync(await handle(request).ConfigureAwait(false)).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The other local instance closed its end of the pipe.
            }
            catch (ObjectDisposedException)
            {
                // Application shutdown closed the pipe.
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // Application shutdown canceled the request.
            }
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        _ = listener.ContinueWith(_ => stopping.Dispose(), TaskScheduler.Default);
    }
}
