using System.IO;
using System.IO.Pipes;
using System.Text;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>
/// One Halcyon process per user. A second launch (e.g. clicking a link in another app) forwards its
/// arguments to the running instance over a current-user-only named pipe, then exits.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    /// <summary>Per user, and per data folder: a copy started with HALCYON_DATA_DIR is a separate browser.</summary>
    private static string Id => "Halcyon.Browser." + Environment.UserName
        + (AppPaths.IsDefaultRoot ? "" : "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(AppPaths.Root.ToLowerInvariant())))[..12]);
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();

    public bool IsFirst { get; }

    public SingleInstance()
    {
        _mutex = new Mutex(true, @"Local\" + Id, out var created);
        IsFirst = created;
    }

    /// <summary>Sends args to the first instance. Returns false if it couldn't be reached.</summary>
    public static bool Forward(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Id, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            var bytes = Encoding.UTF8.GetBytes(string.Join('\n', args));
            client.Write(bytes);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Listens for forwarded launches; <paramref name="onArgs"/> runs on the caller's sync context.</summary>
    public async void Listen(Action<string[]> onArgs)
    {
        var context = SynchronizationContext.Current;
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(Id, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var text = await reader.ReadToEndAsync(_cts.Token);
                var args = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (context is null) onArgs(args); else context.Post(_ => onArgs(args), null);
            }
            catch (OperationCanceledException) { return; }
            catch (IOException) { /* client vanished mid-write: keep listening */ }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (IsFirst) _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
