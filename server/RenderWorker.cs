using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using RdlcStudio.Engine;

namespace RdlcStudio.Server;

/// <summary>
/// Renders in a separate engine process (rdlc-studio stdio), set by RDLC_ENGINE_COMMAND. On Linux the report engine needs
/// Windows text APIs (Uniscribe, GDI): the command runs the Windows engine under Wine. A render that takes too long kills
/// the process, which restarts on the next request.
/// </summary>
public sealed class RenderWorker : IDisposable
{
    private readonly string _file;
    private readonly string[] _args;
    private readonly TimeSpan _timeout;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<long, (Process Proc, TaskCompletionSource<JsonElement> Tcs)> _pending = new();
    private Process? _proc;
    private long _seq;

    public RenderWorker(string command, TimeSpan timeout)
    {
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) throw new ArgumentException("Empty engine command.", nameof(command));
        _file = parts[0];
        _args = parts[1..];
        _timeout = timeout;
    }

    public bool Ready { get; private set; }

    public async Task<JsonElement> Invoke(string method, object parameters, TimeSpan? timeout = null)
    {
        var id = Interlocked.Increment(ref _seq);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        Process proc;
        lock (_gate)
        {
            proc = Ensure();
            _pending[id] = (proc, tcs);
            var line = JsonSerializer.Serialize(new { id, method, @params = parameters }, Json.Options);
            proc.StandardInput.WriteLine(line);
            proc.StandardInput.Flush();
        }
        using var cts = new CancellationTokenSource(timeout ?? _timeout);
        await using (cts.Token.Register(() =>
        {
            if (!tcs.Task.IsCompleted)
            {
                Console.Error.WriteLine($"engine: '{method}' took longer than {(timeout ?? _timeout).TotalSeconds:0}s, restarting the engine");
                Kill(proc, "The report took too long to render and was stopped.");
            }
        }))
        {
            var result = await tcs.Task;
            Ready = true;
            return result;
        }
    }

    private Process Ensure()
    {
        if (_proc is { HasExited: false }) return _proc;
        var info = new ProcessStartInfo(_file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in _args) info.ArgumentList.Add(a);
        info.ArgumentList.Add("stdio");
        var proc = Process.Start(info) ?? throw new InvalidOperationException("The render engine could not start.");
        Console.Error.WriteLine($"engine: started {_file} (pid {proc.Id})");
        proc.EnableRaisingEvents = true;
        proc.Exited += (_, _) => Fail(proc, "The render engine stopped. Retry.");
        _ = Task.Run(() => ReadReplies(proc));
        _ = Task.Run(() => ReadErrors(proc));
        _proc = proc;
        return proc;
    }

    private async Task ReadReplies(Process proc)
    {
        try
        {
            while (await proc.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var id) || !_pending.TryRemove(id, out var entry)) continue;
                    var tcs = entry.Tcs;
                    if (root.TryGetProperty("error", out var err))
                        tcs.TrySetException(new InvalidOperationException(err.TryGetProperty("message", out var m) ? m.GetString() ?? "Render failed." : "Render failed."));
                    else tcs.TrySetResult(root.TryGetProperty("result", out var r) ? r.Clone() : default);
                }
                catch (JsonException) { }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        Fail(proc, "The render engine stopped. Retry.");
    }

    private static async Task ReadErrors(Process proc)
    {
        try
        {
            while (await proc.StandardError.ReadLineAsync() is { } line)
                if (line.Length > 0) Console.Error.WriteLine("engine: " + (line.Length > 400 ? line[..400] : line));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void Kill(Process proc, string message)
    {
        try { proc.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        Fail(proc, message);
    }

    private void Fail(Process proc, string message)
    {
        lock (_gate)
        {
            if (_proc == proc) _proc = null;
        }
        foreach (var (id, entry) in _pending.ToList())
            if (entry.Proc == proc && _pending.TryRemove(id, out _)) entry.Tcs.TrySetException(new InvalidOperationException(message));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_proc is { HasExited: false } p)
            {
                try { p.Kill(entireProcessTree: true); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            _proc = null;
        }
    }
}
