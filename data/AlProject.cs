using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace RdlcStudio.Data;

public static class AlProject
{
    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    { ".alpackages", ".git", "node_modules", ".snapshots", ".vscode", "bin", "obj", ".altestrunner", ".alcache", ".vs", "packages", "dist" };

    sealed class FileEntry { public long Stamp; public long Len; public List<AlReportLink> Links = new(); }
    sealed class RootCache
    {
        public string Signature = "";
        public List<AlReportLink> Links = new();
        public List<(string Path, long Ticks)> Dirs = new();
        public List<(string Path, long Ticks, long Len)> LinkFiles = new();
        public DateTime FullScanAt;
    }

    /// <summary>Safety net: a full directory re-scan is forced at least this often even if nothing looks changed.</summary>
    static readonly TimeSpan FullScanEvery = TimeSpan.FromSeconds(20);

    static readonly ConcurrentDictionary<string, FileEntry> FileCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, RootCache> RootCaches = new(StringComparer.OrdinalIgnoreCase);

    static readonly Regex ObjHead = new(@"(?m)^\s*(report|reportextension)\s+(\d+)\s+(""[^""]+""|\w+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // ---------- public API ----------

    /// <summary>Finds the AL report/reportextension that references the given RDLC layout (walks up to app.json).</summary>
    public static AlReportLink? FindForLayout(string layoutPath)
    {
        try
        {
            var full = Path.GetFullPath(layoutPath);
            var root = FindRoot(Path.GetDirectoryName(full));
            if (root == null) return null;
            var links = IndexRoot(root);
            var norm = NormPath(full);
            var hits = links.Where(l => l.LayoutFiles.Any(f => NormPath(f) == norm)).ToList();
            if (hits.Count == 0)
            {
                // declared path that does not exist on disk (renamed/copied layout): match on declared file name
                var fn = Path.GetFileName(full);
                hits = links.Where(l => l.LayoutFiles.Any(f => string.Equals(Path.GetFileName(f), fn, StringComparison.OrdinalIgnoreCase))).ToList();
                if (hits.Count != 1) return hits.FirstOrDefault(h => h.ObjectType == "report");
            }
            // prefer the object that owns a dataset (report) over extensions
            return hits.OrderBy(h => h.ObjectType == "report" ? 0 : 1).ThenBy(h => h.AlPath, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch { return null; }
    }

    /// <summary>All AL report/reportextension objects with an RDLC layout under <paramref name="folder"/>.</summary>
    public static List<AlReportLink> FindReports(string folder)
    {
        var res = new List<AlReportLink>();
        try
        {
            var full = Path.GetFullPath(folder);
            if (!Directory.Exists(full)) return res;
            var root = FindRoot(full) ?? full;
            // index the whole project, then keep those under folder
            var links = IndexRoot(root);
            var prefix = NormPath(full).TrimEnd('/') + "/";
            res.AddRange(links.Where(l => NormPath(l.AlPath).StartsWith(prefix, StringComparison.Ordinal)));
        }
        catch { }
        return res;
    }

    /// <summary>Parses the dataset, labels and variables of one AL file.</summary>
    public static AlReportModel? Parse(string alPath)
    {
        try
        {
            if (!File.Exists(alPath)) return null;
            return AlParser.ParseText(File.ReadAllText(alPath), Path.GetFullPath(alPath));
        }
        catch { return null; }
    }

    // ---------- internals ----------

    static string NormPath(string p) => p.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();

    static string? FindRoot(string? dir)
    {
        var d = dir;
        while (!string.IsNullOrEmpty(d))
        {
            if (File.Exists(Path.Combine(d, "app.json"))) return d;
            d = Path.GetDirectoryName(d);
        }
        return null;
    }

    static IEnumerable<FileInfo> EnumerateAl(string root, List<(string, long)> dirsSeen)
    {
        // DirectoryInfo enumeration returns FileInfo already filled from the directory listing: no extra stat per file.
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            IEnumerable<FileInfo> files = Array.Empty<FileInfo>(); IEnumerable<DirectoryInfo> dirs = Array.Empty<DirectoryInfo>();
            try { dirsSeen.Add((d.FullName, d.LastWriteTimeUtc.Ticks)); files = d.EnumerateFiles("*.al"); dirs = d.EnumerateDirectories(); } catch { continue; }
            foreach (var f in files) yield return f;
            foreach (var sub in dirs)
            {
                if (SkipDirs.Contains(sub.Name) || sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                stack.Push(sub);
            }
        }
    }

    /// <summary>Cheap validity test: known report files unchanged, no directory touched (file added/removed/renamed), recent full scan.</summary>
    static bool QuickValid(RootCache rc)
    {
        if (DateTime.UtcNow - rc.FullScanAt > FullScanEvery) return false;
        try
        {
            foreach (var (path, ticks, len) in rc.LinkFiles)
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.LastWriteTimeUtc.Ticks != ticks || fi.Length != len) return false;
            }
            foreach (var (path, ticks) in rc.Dirs)
                if (Directory.GetLastWriteTimeUtc(path).Ticks != ticks) return false;
            return true;
        }
        catch { return false; }
    }

    static List<AlReportLink> IndexRoot(string root)
    {
        if (RootCaches.TryGetValue(root, out var cached) && QuickValid(cached)) return cached.Links;
        // signature = path|mtime|len of every .al file (directory walk only, no file is opened)
        var infos = new List<(string Path, long Stamp, long Len)>();
        var dirsSeen = new List<(string, long)>();
        var sig = new System.Text.StringBuilder();
        foreach (var fi in EnumerateAl(root, dirsSeen).OrderBy(x => x.FullName, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                infos.Add((fi.FullName, fi.LastWriteTimeUtc.Ticks, fi.Length));
                sig.Append(fi.FullName).Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append('|').Append(fi.Length).Append('\n');
            }
            catch { }
        }
        var signature = Names.Hash(sig.ToString()).ToString() + ":" + infos.Count;
        if (RootCaches.TryGetValue(root, out var rc) && rc.Signature == signature)
        {
            rc.Dirs = dirsSeen; rc.FullScanAt = DateTime.UtcNow;
            return rc.Links;
        }

        var links = new List<AlReportLink>();
        foreach (var (path, stamp, len) in infos)
        {
            if (FileCache.TryGetValue(path, out var fe) && fe.Stamp == stamp && fe.Len == len) { links.AddRange(fe.Links); continue; }
            var entry = new FileEntry { Stamp = stamp, Len = len };
            try
            {
                if (len < 4_000_000)
                {
                    // cheap pre-check on the first 4 KB: only report / reportextension objects are worth a full read
                    string head;
                    using (var sr = new StreamReader(path))
                    {
                        var buf = new char[4096];
                        int n = sr.Read(buf, 0, buf.Length);
                        head = new string(buf, 0, n);
                    }
                    if (ObjHead.IsMatch(StripComments(head)))
                    {
                        var text = File.ReadAllText(path);
                        if (text.Contains("RDLCLayout", StringComparison.OrdinalIgnoreCase) || text.Contains("LayoutFile", StringComparison.OrdinalIgnoreCase)
                            || text.Contains("rdlc", StringComparison.OrdinalIgnoreCase))
                        {
                            var model = AlParser.ParseText(text, path);
                            if (model != null && model.LayoutPaths.Count > 0)
                                entry.Links.Add(ToLink(model, root, path));
                        }
                    }
                }
            }
            catch { }
            FileCache[path] = entry;
            links.AddRange(entry.Links);
        }
        var linkFiles = infos.Where(i => FileCache.TryGetValue(i.Path, out var fe2) && fe2.Links.Count > 0).Select(i => (i.Path, i.Stamp, i.Len)).ToList();
        RootCaches[root] = new RootCache { Signature = signature, Links = links, Dirs = dirsSeen, LinkFiles = linkFiles, FullScanAt = DateTime.UtcNow };
        return links;
    }

    static string StripComments(string s)
    {
        s = Regex.Replace(s, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(s, @"//[^\n]*", "");
    }

    static AlReportLink ToLink(AlReportModel m, string root, string alPath)
    {
        var link = new AlReportLink
        {
            AlPath = Path.GetFullPath(alPath), ObjectType = m.ObjectType, ObjectId = m.ObjectId, ObjectName = m.ObjectName, Extends = m.Extends
        };
        foreach (var rel in m.LayoutPaths)
        {
            var r = rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string? found = null;
            foreach (var baseDir in new[] { root, Path.GetDirectoryName(alPath) ?? root })
            {
                try
                {
                    var cand = Path.GetFullPath(Path.Combine(baseDir, r));
                    if (File.Exists(cand)) { found = cand; break; }
                }
                catch { }
            }
            // keep the declared (possibly missing) path so a layout copied elsewhere can still be matched by name
            link.LayoutFiles.Add(found ?? Path.GetFullPath(Path.Combine(root, r)));
        }
        return link;
    }
}
