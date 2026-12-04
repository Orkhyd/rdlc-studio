using RdlcStudio.Data;
using RdlcStudio.Data.Tests;

if (args.Length > 0 && args[0] == "corpus") return CorpusRun.Run(args);
if (args.Length > 1 && args[0] == "show")
{
    // show <rdl> <originPath|-> [fieldRegex]
    var xml = File.ReadAllText(args[1]);
    var origin = args.Length > 2 && args[2] != "-" ? args[2] : args[1];
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var res = ReportData.Generate(xml, origin, new GenerateOptions());
    Console.WriteLine($"Generate #1 {sw.ElapsedMilliseconds} ms");
    sw.Restart(); res = ReportData.Generate(xml, origin, new GenerateOptions()); Console.WriteLine($"Generate #2 {sw.ElapsedMilliseconds} ms");
    sw.Restart(); var rr = RdlReader.Parse(xml); Console.WriteLine($"RdlReader.Parse {sw.ElapsedMilliseconds} ms ({rr.Tablixes.Count} tablix, {rr.Units.Count} units, {rr.DataSets.Sum(d => d.Fields.Count)} fields)");
    for (int i = 0; i < 4; i++) { sw.Restart(); AlProject.FindForLayout(origin); Console.WriteLine($"FindForLayout #{i} {sw.Elapsed.TotalMilliseconds:0.0} ms"); }
    var al = AlProject.FindForLayout(origin);
    sw.Restart(); ModelBuilder.BuildAll(rr, al == null ? null : AlProject.Parse(al.AlPath)); Console.WriteLine($"Parse AL + Build {sw.ElapsedMilliseconds} ms");
    foreach (var n in res.Notes) Console.WriteLine("NOTE " + n);
    var rx = new System.Text.RegularExpressions.Regex(args.Length > 3 ? args[3] : ".");
    foreach (var f in ReportData.InferSchema(xml, origin).Where(f => rx.IsMatch(f.Name)))
        Console.WriteLine($"{f.Name,-45} {f.TypeName,-18} {f.DataItem}  {f.Source}");
    return 0;
}
return UnitTests.RunAll();
