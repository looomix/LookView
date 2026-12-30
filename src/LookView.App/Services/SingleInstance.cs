using System.IO.Pipes;
using System.Text;

namespace LookView.App.Services;

/// <summary>Ensures only one LookView process runs; new invocations forward file/folder paths (or a plain "activate") to the running window.</summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\LookView.SingleInstance.v1";
    private const string PipeName = "LookView.SingleInstance.Pipe.v1";
    private const string ActivateCommand = "--activate";
    private const int ConnectAttempts = 4;

    private Mutex? _mutex;
    private readonly CancellationTokenSource _cts = new();
    private readonly Action<string>? _onOpen;
    private readonly Action? _onActivate;
    private readonly Action<string>? _onLanguage;
    private const string LanguagePrefix = "--lang=";

    public bool IsPrimary { get; }
    /// <summary>For a secondary instance: true when the request was actually delivered to the primary instance.</summary>
    public bool Forwarded { get; private set; }

    private SingleInstance(bool primary, Mutex? mutex, Action<string>? onOpen, Action? onActivate, Action<string>? onLanguage)
    {
        IsPrimary = primary;
        _mutex = mutex;
        _onOpen = onOpen;
        _onActivate = onActivate;
        _onLanguage = onLanguage;
    }

    public static SingleInstance Acquire(string[] args, Action<string> onOpen, Action? onActivate = null, Action<string>? onLanguage = null)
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
            return new SingleInstance(true, null, onOpen, onActivate, onLanguage);
        }

        var instance = new SingleInstance(created, created ? mutex : null, onOpen, onActivate, onLanguage);
        if (!created)
        {
            var paths = args.Where(IsPathArgument).Select(a => Path.GetFullPath(a)).ToList();
            var langArg = args.FirstOrDefault(a => a.StartsWith(LanguagePrefix, StringComparison.OrdinalIgnoreCase));
            bool sent = false;
            for (int attempt = 0; attempt < ConnectAttempts && !sent; attempt++)
            {
                try
                {
                    using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                    // The primary instance may still be starting up: retry a few times with a short timeout.
                    client.Connect(attempt == 0 ? 700 : 500);
                    using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                    foreach (var p in paths) writer.WriteLine(p);
                    if (langArg is not null) writer.WriteLine(langArg);
                    if (paths.Count == 0) writer.WriteLine(ActivateCommand);
                    sent = true;
                }
                catch
                {
                    if (attempt < ConnectAttempts - 1) { try { Thread.Sleep(250); } catch { /* ignore */ } }
                }
            }
            instance.Forwarded = sent;
            mutex.Dispose();
            return instance;
        }

        instance.StartServer();
        return instance;
    }

    private static bool IsPathArgument(string a)
    {
        if (string.IsNullOrWhiteSpace(a) || a.StartsWith("--")) return false;
        try { return File.Exists(a) || Directory.Exists(a); } catch { return false; }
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
                    while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        if (line == ActivateCommand)
                        {
                            _onActivate?.Invoke();
                            continue;
                        }
                        if (line.StartsWith(LanguagePrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            var code = line[LanguagePrefix.Length..].Trim();
                            if (code.Length > 0) _onLanguage?.Invoke(code);
                            continue;
                        }
                        try
                        {
                            var full = Path.GetFullPath(line);
                            if (File.Exists(full) || Directory.Exists(full)) _onOpen?.Invoke(full);
                        }
                        catch { /* ignore malformed line */ }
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
