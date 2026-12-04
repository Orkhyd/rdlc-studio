using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using RdlcStudio.Data;
using RdlcStudio.Engine;

namespace RdlcStudio.Server;

/// <summary>The report open in the browser: its text on disk, undo history, preview data and file watching.</summary>
public sealed class Workspace : IDisposable
{
    private sealed class Prefs
    {
        public List<string> Recent { get; set; } = new();
        public Dictionary<string, string> DataFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public int Lines { get; set; } = 5;
        public string Culture { get; set; } = "";
        public string? Folder { get; set; }
    }

    private readonly Dispatcher _engine = new();
    private readonly object _gate = new();
    private readonly string _prefsPath;
    private readonly Prefs _prefs;
    private readonly ConcurrentDictionary<Guid, Channel<object>> _subscribers = new();
    private readonly List<(string Text, string Label)> _undo = new();
    private readonly List<(string Text, string Label)> _redo = new();

    private string? _path;
    private string? _al;
    private TextFile _file = new("", false);
    private string _dataJson = "";
    private string _dataSource = "generated";
    private string? _dataFile;
    private List<string> _dataNotes = new();
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private readonly Sandbox? _sandbox;
    private readonly RenderWorker? _worker;

    /// <summary>Public mode: a visitor's own copy of the samples, the only folder this workspace may read or write.</summary>
    public sealed record Sandbox(string Root, string Samples, string DefaultReport);

    public Workspace(Sandbox? sandbox = null, RenderWorker? worker = null)
    {
        _sandbox = sandbox;
        _worker = worker;
        if (sandbox != null)
        {
            _prefsPath = Path.Combine(sandbox.Root, ".settings.json");
            _prefs = new Prefs();
            CopySamples(sandbox);
            return;
        }
        _prefsPath = Environment.GetEnvironmentVariable("RDLC_STUDIO_SETTINGS") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RdlcStudio", "settings.json");
        try { _prefs = JsonSerializer.Deserialize<Prefs>(File.ReadAllText(_prefsPath), Json.Options) ?? new Prefs(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { _prefs = new Prefs(); }
        if (worker == null) _ = Task.Run(Dispatcher.Warmup);
    }

    public string? Root => _sandbox?.Root;

    private static readonly string[] SampleExtensions = [".rdlc", ".rdl", ".json", ".xml", ".xlsx"];

    private static void CopySamples(Sandbox s)
    {
        Directory.CreateDirectory(s.Root);
        foreach (var f in Directory.EnumerateFiles(s.Root)) File.Delete(f);
        if (!Directory.Exists(s.Samples)) return;
        foreach (var f in Directory.EnumerateFiles(s.Samples))
        {
            var info = new FileInfo(f);
            if (info.LinkTarget != null || info.Length > 5 * 1024 * 1024 || !SampleExtensions.Contains(info.Extension.ToLowerInvariant())) continue;
            File.Copy(f, Path.Combine(s.Root, info.Name), true);
        }
    }

    /// <summary>A path inside the sandbox (relative paths are taken from its root), else an error.</summary>
    private string Inside(string raw, bool layout)
    {
        var root = Path.GetFullPath(_sandbox!.Root);
        var name = raw.Trim().Trim('"');
        if (name.Length == 0 || name.Contains('\0')) throw new UnauthorizedAccessException("Invalid file name.");
        var full = Path.GetFullPath(Path.Combine(root, name));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.GetDirectoryName(full) != root)
            throw new UnauthorizedAccessException("Only the sample reports of this sandbox can be opened here.");
        if (layout && !(full.EndsWith(".rdlc", StringComparison.OrdinalIgnoreCase) || full.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase)))
            throw new UnauthorizedAccessException("Only .rdlc and .rdl layouts can be opened here.");
        if (File.Exists(full) && new FileInfo(full).LinkTarget != null) throw new UnauthorizedAccessException("Links are not allowed.");
        return full;
    }

    private void OpenDefault()
    {
        var s = _sandbox!;
        var first = Path.Combine(s.Root, s.DefaultReport);
        if (!File.Exists(first)) first = Directory.EnumerateFiles(s.Root).Where(f => f.EndsWith(".rdlc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).FirstOrDefault() ?? "";
        if (File.Exists(first)) Open(first);
    }

    private void SavePrefs()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_prefsPath)!);
            File.WriteAllText(_prefsPath, JsonSerializer.Serialize(_prefs, Json.Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- requests -----------------------------------------------------------------------------------------

    public object? Handle(string method, JsonElement p)
    {
        switch (method)
        {
            case "open":
                lock (_gate)
                {
                    if (_path == null && _sandbox != null) OpenDefault();
                    else if (_path == null && _prefs.Recent.FirstOrDefault(File.Exists) is { } last) Open(last);
                    return Session();
                }
            case "openReport":
                lock (_gate)
                {
                    Open(_sandbox != null ? Inside(Str(p, "path"), true) : Str(p, "path"));
                    return Session();
                }
            case "reset":
                lock (_gate)
                {
                    if (_sandbox == null) throw new EditException("Only the public sandbox can be reset.");
                    _path = null;
                    _undo.Clear();
                    _redo.Clear();
                    CopySamples(_sandbox);
                    OpenDefault();
                    Broadcast(new { type = "doc", doc = _path == null ? null : Doc(), reason = "external" });
                    return Session();
                }
            case "newReport":
                lock (_gate)
                {
                    var path = _sandbox != null ? Inside(Path.GetFileName(Str(p, "path")), true) : Path.GetFullPath(Str(p, "path"));
                    if (File.Exists(path)) throw new EditException("This file already exists.");
                    if (_sandbox != null && Directory.EnumerateFiles(_sandbox.Root).Count() >= 40) throw new EditException("This sandbox holds too many files: reset it first.");
                    TextFile.Write(path, Starter.Create(_sandbox != null ? null : Opt(p, "alPath"), Path.GetFileNameWithoutExtension(path)), true);
                    Open(path);
                    return Session();
                }
            case "reports":
            {
                if (_sandbox != null)
                {
                    var listed = JsonSerializer.SerializeToElement(Dispatcher.ListReports(_sandbox.Root, 200), Json.Options);
                    return new { folder = "samples", files = listed.GetProperty("files"), recent = Array.Empty<string>(), sandbox = true };
                }
                var folder = Opt(p, "folder");
                lock (_gate)
                {
                    folder = string.IsNullOrWhiteSpace(folder) ? _prefs.Folder ?? (_path != null ? ProjectRoot(_path) : Environment.CurrentDirectory) : folder;
                    if (!Directory.Exists(folder)) throw new EditException("This folder does not exist.");
                    if (Opt(p, "folder") != null)
                    {
                        _prefs.Folder = folder;
                        SavePrefs();
                    }
                }
                var list = JsonSerializer.SerializeToElement(Dispatcher.ListReports(folder, 2000), Json.Options);
                return new { folder, files = list.GetProperty("files"), recent = _prefs.Recent.Where(File.Exists) };
            }
            case "apply":
                lock (_gate)
                {
                    Need();
                    var (next, ids) = Editor.Apply(_file.Text, Editor.ParseOps(p.GetProperty("ops")));
                    if (next != _file.Text)
                    {
                        _undo.Add((_file.Text, Opt(p, "label") ?? "Edit"));
                        if (_undo.Count > 200) _undo.RemoveAt(0);
                        _redo.Clear();
                        Write(next);
                    }
                    return new { ids, doc = Doc() };
                }
            case "undo": lock (_gate) { Step(_undo, _redo); return null; }
            case "redo": lock (_gate) { Step(_redo, _undo); return null; }
            case "copy": return Engine("copy", p);
            case "image": return Engine("image", p);
            case "snippet":
            {
                var s = (Snippet)Engine("snippet", p)!;
                return new { s.Id, s.Start, s.End, s.StartLine, s.EndLine, s.Xml, path = _path };
            }
            case "text": lock (_gate) { Need(); return new { xml = _file.Text }; }
            case "setText":
                lock (_gate)
                {
                    Need();
                    var xml = Str(p, "xml");
                    _ = new Report(xml); // refuse to save something unreadable
                    if (xml != _file.Text)
                    {
                        _undo.Add((_file.Text, "Edit XML"));
                        _redo.Clear();
                        Write(xml);
                    }
                    return Doc();
                }
            case "render": return Render("PDF", true);
            case "export": return Render(Str(p, "format"), false);
            case "data.generate":
                lock (_gate)
                {
                    Need();
                    _prefs.DataFiles.Remove(_path!);
                    SavePrefs();
                    var opt = new GenerateOptions { AlPath = _al, LineCount = _sandbox != null ? Math.Clamp(p.GetProperty("lines").GetInt32(), 0, 200) : p.GetProperty("lines").GetInt32() };
                    return SetData(ReportData.Generate(_file.Text, _path, opt), null);
                }
            case "data.import":
                lock (_gate)
                {
                    Need();
                    ReportDataResult d;
                    if (Opt(p, "base64") is { } b64)
                    {
                        using var ms = new MemoryStream(Convert.FromBase64String(b64));
                        d = ReportData.ImportXlsx(ms, _file.Text);
                    }
                    else d = ReportData.ImportText(Str(p, "text"), _file.Text);
                    Refuse(d);
                    return SetData(d, Opt(p, "name"));
                }
            case "data.set":
                lock (_gate)
                {
                    Need();
                    var d = ReportData.ImportText(Str(p, "json"), _file.Text);
                    Refuse(d);
                    return SetData(d, _dataFile);
                }
            case "data.save":
                lock (_gate)
                {
                    Need();
                    var target = Path.Combine(Path.GetDirectoryName(_path!)!, Path.GetFileNameWithoutExtension(_path!) + ".data.json");
                    File.WriteAllText(target, _dataJson);
                    _dataFile = target;
                    _dataSource = "json";
                    return new { path = target };
                }
            case "settings":
                lock (_gate)
                {
                    if (p.TryGetProperty("lines", out var l) && l.ValueKind == JsonValueKind.Number) _prefs.Lines = Math.Clamp(l.GetInt32(), 1, 200);
                    if (Opt(p, "culture") is { } c) _prefs.Culture = c;
                    SavePrefs();
                    return Settings();
                }
            default:
                throw new EditException($"Unknown request '{method}'.");
        }
    }

    private static void Refuse(ReportDataResult d)
    {
        if (d.DataSets.Values.Sum(x => x.Count) == 0) throw new EditException(d.Notes.FirstOrDefault() ?? "The file holds no rows.");
    }

    private void Need()
    {
        if (_path == null) throw new EditException("No report is open.");
    }

    private object? Engine(string method, JsonElement p)
    {
        string xml;
        lock (_gate)
        {
            Need();
            xml = _file.Text;
        }
        var args = new Dictionary<string, object?> { ["xml"] = xml };
        foreach (var x in p.EnumerateObject()) args[x.Name] = x.Value;
        return _engine.Invoke(method, JsonSerializer.SerializeToElement(args, Json.Options));
    }

    private object? Render(string format, bool map)
    {
        string xml, json;
        string? path, al;
        lock (_gate)
        {
            Need();
            (xml, json, path, al) = (_file.Text, _dataJson, _path, _al);
        }
        if (_sandbox != null && format.ToUpperInvariant() is not ("PDF" or "PNG" or "DOCX" or "XLSX")) throw new EditException($"Unknown format '{format}'.");
        var args = new { xml, data = json, path, alPath = al, format, mapItems = map, culture = _prefs.Culture };
        if (_worker != null) return _worker.Invoke("render", args).GetAwaiter().GetResult();
        return _engine.Invoke("render", JsonSerializer.SerializeToElement(args, Json.Options));
    }

    // ---- state --------------------------------------------------------------------------------------------

    public void Open(string rawPath)
    {
        lock (_gate)
        {
            var path = Path.GetFullPath(rawPath.Trim().Trim('"'));
            if (!File.Exists(path)) throw new EditException($"{path} does not exist.");
            string? al = null;
            if (_sandbox != null) path = Inside(path, true);
            else if (path.EndsWith(".al", StringComparison.OrdinalIgnoreCase))
            {
                al = path;
                path = AlProject.FindReports(Path.GetDirectoryName(path)!).FirstOrDefault(l => string.Equals(l.AlPath, al, StringComparison.OrdinalIgnoreCase))?.LayoutFiles
                    .FirstOrDefault(f => f.EndsWith(".rdlc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                    ?? throw new EditException("This AL object has no RDLC layout on disk.");
            }
            var file = TextFile.Read(path);
            _ = new Report(file.Text);
            _path = path;
            _file = file;
            _al = _sandbox != null ? null : al ?? AlProject.FindForLayout(path)?.AlPath;
            _undo.Clear();
            _redo.Clear();
            _prefs.Recent.RemoveAll(r => string.Equals(r, path, StringComparison.OrdinalIgnoreCase));
            _prefs.Recent.Insert(0, path);
            if (_prefs.Recent.Count > 12) _prefs.Recent.RemoveRange(12, _prefs.Recent.Count - 12);
            SavePrefs();
            LoadData();
            if (_sandbox == null) Watch();
        }
    }

    private void LoadData()
    {
        var stem = Path.Combine(Path.GetDirectoryName(_path!)!, Path.GetFileNameWithoutExtension(_path!));
        var sidecar = new[] { ".data.json", ".data.xml", ".data.xlsx" }.Select(x => stem + x).FirstOrDefault(File.Exists);
        if (sidecar != null)
        {
            var d = ReportData.ImportFile(sidecar, _file.Text);
            if (d.DataSets.Values.Any(r => r.Count > 0))
            {
                SetData(d, sidecar);
                return;
            }
        }
        SetData(ReportData.Generate(_file.Text, _path, new GenerateOptions { AlPath = _al, LineCount = _prefs.Lines }), null);
    }

    private object SetData(ReportDataResult d, string? file)
    {
        _dataJson = ReportData.ToJson(d);
        _dataSource = d.Source;
        _dataFile = file;
        _dataNotes = d.Notes;
        return DataState();
    }

    private object DataState() => new { json = _dataJson, source = _dataSource, file = _dataFile, notes = _dataNotes };
    private object Settings() => new { lines = _prefs.Lines, culture = _prefs.Culture };

    private object Doc() => new
    {
        info = new { path = _path, name = Path.GetFileName(_path), alPath = _al, canUndo = _undo.Count > 0, canRedo = _redo.Count > 0, dirty = false },
        model = _engine.Model(_file.Text, _path, _al),
    };

    private object Session() => _path == null
        ? new { doc = (object?)null, data = (object?)null, settings = Settings() }
        : new { doc = Doc(), data = DataState(), settings = Settings() };

    private void Write(string text)
    {
        TextFile.Write(_path!, text, _file.Bom);
        _file = _file with { Text = text };
    }

    private void Step(List<(string Text, string Label)> from, List<(string Text, string Label)> to)
    {
        Need();
        if (from.Count == 0) return;
        var (text, label) = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add((_file.Text, label));
        Write(text);
        Broadcast(new { type = "doc", doc = Doc(), reason = "undo" });
    }

    private static string ProjectRoot(string path)
    {
        for (var d = Directory.GetParent(path); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "app.json")) || Directory.Exists(Path.Combine(d.FullName, ".git"))) return d.FullName;
        return Path.GetDirectoryName(path)!;
    }

    // ---- watching -----------------------------------------------------------------------------------------

    private void Watch()
    {
        _watcher?.Dispose();
        _watcher = new FileSystemWatcher(Path.GetDirectoryName(_path!)!) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        void OnChange(object _, FileSystemEventArgs e)
        {
            var stem = Path.GetFileNameWithoutExtension(_path!);
            var name = Path.GetFileName(e.FullPath);
            if (!name.Equals(Path.GetFileName(_path!), StringComparison.OrdinalIgnoreCase) && !name.StartsWith(stem + ".data.", StringComparison.OrdinalIgnoreCase)) return;
            _debounce?.Dispose();
            _debounce = new Timer(_ => Reload(), null, 120, Timeout.Infinite);
        }
        _watcher.Changed += OnChange;
        _watcher.Created += OnChange;
        _watcher.Renamed += (s, e) => OnChange(s, e);
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Another program (an AI agent, VS Code, git) changed the files.</summary>
    private void Reload()
    {
        lock (_gate)
        {
            if (_path == null || !File.Exists(_path)) return;
            try
            {
                var now = TextFile.Read(_path);
                if (now.Text != _file.Text)
                {
                    try { _ = new Report(now.Text); }
                    catch (Exception e) when (e is System.Xml.XmlException or InvalidOperationException)
                    {
                        Broadcast(new { type = "problem", message = e.Message });
                        return;
                    }
                    _undo.Add((_file.Text, "External change"));
                    _redo.Clear();
                    _file = now;
                    Broadcast(new { type = "doc", doc = Doc(), reason = "external" });
                }
                if (_dataFile != null && File.Exists(_dataFile))
                {
                    var d = ReportData.ImportFile(_dataFile, _file.Text);
                    if (d.DataSets.Values.Any(r => r.Count > 0) && ReportData.ToJson(d) != _dataJson)
                    {
                        SetData(d, _dataFile);
                        Broadcast(new { type = "data", data = DataState() });
                    }
                }
            }
            catch (IOException)
            {
                // Still being written: the next notification comes through.
            }
        }
    }

    public (Guid Id, ChannelReader<object> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var c = Channel.CreateBounded<object>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });
        _subscribers[id] = c;
        return (id, c.Reader);
    }

    public void Unsubscribe(Guid id) => _subscribers.TryRemove(id, out _);

    private void Broadcast(object e)
    {
        foreach (var c in _subscribers.Values) c.Writer.TryWrite(e);
    }

    private static string? Opt(JsonElement p, string n) => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static string Str(JsonElement p, string n) => Opt(p, n) ?? throw new EditException($"Missing '{n}'.");

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
    }
}
