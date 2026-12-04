using System.Diagnostics;
using System.Text.Json;
using RdlcStudio.Data;

namespace RdlcStudio.Data.Tests;

/// <summary>dotnet run --project data.tests -- corpus [corpusDir] [corpus.json] [--no-al] [--dump out]</summary>
internal static class CorpusRun
{
    public static int Run(string[] args)
    {
        string dir = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : "";
        string json = args.Length > 2 && !args[2].StartsWith("--") ? args[2] : Path.Combine(Path.GetDirectoryName(dir.TrimEnd('\\', '/'))!, "corpus.json");
        bool noAl = args.Contains("--no-al");
        string? dump = args.SkipWhile(a => a != "--dump").Skip(1).FirstOrDefault();
        var origin = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(json))
            foreach (var e in JsonDocument.Parse(File.ReadAllText(json)).RootElement.EnumerateArray())
                origin[e.GetProperty("file").GetString()!] = e.GetProperty("origin").GetString()!;

        var files = Directory.GetFiles(dir).Where(f => f.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".rdlc", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToList();
        int exceptions = 0, rtFail = 0, withAl = 0, tabTotal = 0, tabOk = 0, tabNoDs = 0, emptyDs = 0, noRows = 0;
        var times = new List<double>(); var schemaTimes = new List<double>(); var worst = new List<(string, double)>();
        var failures = new List<string>(); var tabFails = new List<string>();
        long totalRows = 0;
        var sw = new Stopwatch();
        if (files.Count > 0) { var x = File.ReadAllText(files[0]); ReportData.Generate(x, null, new GenerateOptions()); }
        foreach (var f in files)
        {
            var name = Path.GetFileName(f);
            try
            {
                var xml = File.ReadAllText(f);
                string? rdlPath = noAl ? f : (origin.TryGetValue(name, out var o) && File.Exists(o) ? o : f);
                if (!noAl) AlProject.FindForLayout(rdlPath);   // index warm-up (first hit of a repo is not part of the per-report timing)
                sw.Restart();
                var schema = ReportData.InferSchema(xml, rdlPath);
                schemaTimes.Add(sw.Elapsed.TotalMilliseconds);
                sw.Restart();
                var res = ReportData.Generate(xml, rdlPath, new GenerateOptions { LineCount = 5 });
                sw.Stop();
                times.Add(sw.Elapsed.TotalMilliseconds); worst.Add((name, sw.Elapsed.TotalMilliseconds));
                if (res.Notes.Any(n => n.StartsWith("Source AL :"))) withAl++;
                if (res.Notes.Any(n => n.StartsWith("Génération dégradée"))) { exceptions++; failures.Add($"{name}: {res.Notes.First(n => n.StartsWith("Génération dégradée"))}"); }
                var text = ReportData.ToJson(res);
                var back = ReportData.ImportText(text, xml);
                string? diff = Compare(res, back);
                if (diff != null) { rtFail++; failures.Add($"{name}: roundtrip {diff}"); }
                totalRows += res.DataSets.Values.Sum(r => r.Count);
                if (res.DataSets.Count == 0) emptyDs++;
                if (res.DataSets.Values.Any(r => r.Count == 0)) noRows++;

                var info = RdlReader.Parse(xml);
                foreach (var tx in info.Tablixes)
                {
                    if (tx.Filters.Count == 0) continue;
                    var dsn = tx.DataSet ?? info.DataSets.FirstOrDefault()?.Name;
                    if (dsn == null || !res.DataSets.TryGetValue(dsn, out var rows)) { tabNoDs++; continue; }
                    var ds = info.DataSets.First(d => d.Name.Equals(dsn, StringComparison.OrdinalIgnoreCase));
                    if (tx.Filters.Any(s => !ds.Fields.Any(ff => ff.Name.Equals(s.Field, StringComparison.OrdinalIgnoreCase)))) { tabNoDs++; continue; }
                    tabTotal++;
                    var df = tx.Filters.Select(s => (s, key: ds.Fields.First(ff => ff.Name.Equals(s.Field, StringComparison.OrdinalIgnoreCase)).DataField)).ToList();
                    bool ok = rows.Any(r => df.All(p => p.s.Eval(r.TryGetValue(p.key, out var v) ? v : null)));
                    if (ok) tabOk++; else tabFails.Add($"{name} / {tx.Name}: " + string.Join(" AND ", tx.Filters.Select(s => $"{s.Transform}({s.Field}) {s.Operator} [{string.Join("|", s.Values)}] {s.DataType}")));
                }
                if (dump != null)
                {
                    Directory.CreateDirectory(dump);
                    File.WriteAllText(Path.Combine(dump, name + ".json"), text);
                    File.WriteAllText(Path.Combine(dump, name + ".notes.txt"), string.Join("\n", res.Notes));
                }
            }
            catch (Exception ex)
            {
                exceptions++; failures.Add($"{name}: EXCEPTION {ex.GetType().Name}: {ex.Message}");
            }
        }
        Console.WriteLine($"Fichiers: {files.Count}  exceptions: {exceptions}  roundtrip KO: {rtFail}  avec AL: {withAl}  jeux vides: {emptyDs}  datasets 0 ligne: {noRows}");
        Console.WriteLine($"Lignes générées (total): {totalRows}  moyenne/rapport: {(files.Count > 0 ? totalRows / (double)files.Count : 0):0.0}");
        if (times.Count > 0)
            Console.WriteLine($"Temps Generate seul: >150 ms: {times.Count(t => t > 150)}/{times.Count} ; InferSchema seul: moyen {schemaTimes.Average():0.0} ms max {schemaTimes.Max():0.0} ms");
        if (times.Count > 0)
            Console.WriteLine($"Temps Generate: moyen {times.Average():0.0} ms  médian {times.OrderBy(t => t).ElementAt(times.Count / 2):0.0} ms  p95 {times.OrderBy(t => t).ElementAt((int)(times.Count * 0.95)):0.0} ms  max {times.Max():0.0} ms ({worst.OrderByDescending(w => w.Item2).First().Item1})");
        Console.WriteLine($"Plausibilité Tablix (filtre simple): {tabOk}/{tabTotal} = {(tabTotal > 0 ? 100.0 * tabOk / tabTotal : 100):0.0}%  (ignorés, dataset/champ hors schéma: {tabNoDs})");
        foreach (var t in tabFails.Take(25)) Console.WriteLine("  KO tablix: " + t);
        foreach (var t in failures.Take(25)) Console.WriteLine("  KO: " + t);
        return exceptions == 0 && rtFail == 0 ? 0 : 1;
    }

    static string? Compare(ReportDataResult a, ReportDataResult b)
    {
        if (a.DataSets.Count != b.DataSets.Count) return $"datasets {a.DataSets.Count} vs {b.DataSets.Count}";
        foreach (var (ds, rows) in a.DataSets)
        {
            if (!b.DataSets.TryGetValue(ds, out var rb)) return "dataset manquant " + ds;
            if (rows.Count != rb.Count) return $"{ds} lignes {rows.Count} vs {rb.Count}";
            for (int i = 0; i < rows.Count; i++)
                foreach (var (k, v) in rows[i])
                {
                    if (!rb[i].TryGetValue(k, out var w)) return $"{ds}[{i}].{k} absent";
                    if (!Eq(v, w)) return $"{ds}[{i}].{k}: {Show(v)} vs {Show(w)}";
                }
        }
        if (a.Parameters.Count != b.Parameters.Count) return "params " + a.Parameters.Count + " vs " + b.Parameters.Count;
        foreach (var (k, v) in a.Parameters) if (!b.Parameters.TryGetValue(k, out var w) || v != w) return "param " + k;
        return null;
    }

    static string Show(object? v) => v == null ? "null" : v is byte[] b ? $"byte[{b.Length}]" : $"{v.GetType().Name}:{v}";

    public static bool Eq(object? v, object? w)
    {
        if (v == null || w == null) return v == null && w == null;
        if (v is byte[] x && w is byte[] y) return x.AsSpan().SequenceEqual(y);
        if (v is decimal d1 && w is decimal d2) return d1 == d2;
        if (v.GetType() != w.GetType()) return false;
        return v.Equals(w);
    }
}
