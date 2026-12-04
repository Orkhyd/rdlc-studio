using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace RdlcStudio.Server;

/// <summary>Public mode: one workspace per visitor (cookie), each on its own copy of the samples, dropped when idle.</summary>
public sealed class Sessions : IDisposable
{
    private const string Cookie = "rdlc_sid";

    private sealed class Entry(Workspace workspace)
    {
        public Workspace Workspace { get; } = workspace;
        public DateTime LastSeen { get; set; } = DateTime.UtcNow;
    }

    private readonly string _root;
    private readonly string _samples;
    private readonly string _defaultReport;
    private readonly int _max;
    private readonly TimeSpan _idle;
    private readonly RenderWorker? _worker;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly Timer _sweep;

    public Sessions(string root, string samples, string defaultReport, int max, TimeSpan idle, RenderWorker? worker)
    {
        _root = Path.GetFullPath(root);
        _samples = Path.GetFullPath(samples);
        _defaultReport = Path.GetFileName(defaultReport);
        _max = Math.Max(1, max);
        _idle = idle;
        _worker = worker;
        Directory.CreateDirectory(_root);
        foreach (var d in Directory.EnumerateDirectories(_root)) TryDelete(d);
        _sweep = new Timer(_ => Sweep(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    /// <summary>The visitor's id, set as a cookie when missing (on the page, so that the page's requests and its event stream share it).</summary>
    public string Id(HttpContext ctx)
    {
        var sid = ctx.Request.Cookies[Cookie];
        if (sid is { Length: 32 } && sid.All(char.IsAsciiHexDigitLower)) return sid;
        sid = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var https = ctx.Request.IsHttps || string.Equals(ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault(), "https", StringComparison.OrdinalIgnoreCase);
        ctx.Response.Cookies.Append(Cookie, sid, new CookieOptions { HttpOnly = true, Secure = https, SameSite = SameSiteMode.Lax, Path = "/", IsEssential = true });
        return sid;
    }

    public Workspace For(HttpContext ctx)
    {
        var sid = Id(ctx);
        if (_entries.TryGetValue(sid, out var found))
        {
            found.LastSeen = DateTime.UtcNow;
            return found.Workspace;
        }
        lock (_gate)
        {
            if (_entries.TryGetValue(sid, out found)) return found.Workspace;
            while (_entries.Count >= _max && _entries.OrderBy(e => e.Value.LastSeen).FirstOrDefault() is { Key: { } oldest }) Drop(oldest);
            var ws = new Workspace(new Workspace.Sandbox(Path.Combine(_root, sid), _samples, _defaultReport), _worker);
            _entries[sid] = new Entry(ws);
            return ws;
        }
    }

    public int Count => _entries.Count;

    private void Sweep()
    {
        var limit = DateTime.UtcNow - _idle;
        lock (_gate)
            foreach (var (sid, e) in _entries.ToList())
                if (e.LastSeen < limit) Drop(sid);
    }

    private void Drop(string sid)
    {
        if (!_entries.TryRemove(sid, out var e)) return;
        e.Workspace.Dispose();
        TryDelete(Path.Combine(_root, sid));
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _sweep.Dispose();
        foreach (var sid in _entries.Keys.ToList()) Drop(sid);
    }
}
