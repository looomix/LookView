using System.IO.Pipes;
using System.Text;

namespace LookView.App.Services;

/// <summary>Ensures only one LookView process runs; new invocations forward the file path to the running window.</summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\LookView.SingleInstance.v1";
    private const string PipeName = "LookView.SingleInstance.Pipe.v1";

    private Mutex? _mutex;
    private readonly CancellationTokenSource _cts = new();
    private readonly Action<string>? _onOpen;

    public bool IsPrimary { get; }

    private SingleInstance(bool primary, Mutex? mutex, Action<string>? onOpen)
    {
        IsPrimary = primary;
        _mutex = mutex;
        _onOpen = onOpen;
    }

    public static SingleInstance Acquire(string[] args, Action<string> onOpen)
    {
        Mutex mutex;
        bool created;
        try
        {
            mutex = new Mutex(initiallyOwned: true, MutexName, out created);
        }
        catch
        {
            // If the mutex cannot be created, continue as a normal single process.
            return new SingleInstance(true, null, onOpen);
        }

        var instance = new SingleInstance(created, created ? mutex : null, onOpen);
        if (!created)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(1200);
                using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                foreach (var a in args.Where(IsFileArgument))
                {
                    writer.WriteLine(Path.GetFullPath(a));
                }
            }
            catch
            {
                // Primary may be starting up; nothing else to do.
            }
            mutex.Dispose();
            return instance;
        }

        instance.StartServer();
        return instance;
    }

    private static bool IsFileArgument(string a)
    {
        if (string.IsNullOrWhiteSpace(a) || a.StartsWith("--")) return false;
        try { return File.Exists(a); } catch { return false; }
    }

    private void StartServer()
    {
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string? line;
                    while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) is not null)
                    {
                        if (!string.IsNullOrWhiteSpace(line) && File.Exists(line))
                        {
                            _onOpen?.Invoke(line);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try { await Task.Delay(300, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }, ct);
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { /* ignore */ }
        if (_mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { /* ignore */ }
            try { _mutex.Dispose(); } catch { /* ignore */ }
            _mutex = null;
        }
    }
}
