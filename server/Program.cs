using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using RdlcStudio.Engine;
using RdlcStudio.Server;

// Usage: RdlcStudio.Server [report] [--port 5179] [--no-browser]
// Public sandbox (behind a reverse proxy): RDLC_PUBLIC_MODE=true PORT=4430 RDLC_SAMPLES_DIR=… RDLC_WORK_DIR=…
var publicMode = RdlcStudio.Engine.Sandbox.PublicMode;
var port = int.TryParse(Environment.GetEnvironmentVariable("PORT"), out var envPort) ? envPort : 5179;
string? report = null;
var browser = !publicMode;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--port" && i + 1 < args.Length) port = int.Parse(args[++i]);
    else if (args[i] == "--no-browser") browser = false;
    else if (!args[i].StartsWith("--")) report = args[i];
}

// Another copy may hold the port, or Windows may have reserved it: take any free one then.
if (!publicMode)
{
    try
    {
        using var probe = new TcpListener(IPAddress.Loopback, port);
        probe.Start();
    }
    catch (SocketException)
    {
        port = 0;
    }
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(publicMode ? IPAddress.Any : IPAddress.Loopback, port);
    k.Limits.MaxRequestBodySize = publicMode ? 10 * 1024 * 1024 : 200 * 1024 * 1024;
    k.AddServerHeader = false;
});
var app = builder.Build();
var engineCommand = Environment.GetEnvironmentVariable("RDLC_ENGINE_COMMAND");
var renderTimeout = TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("RDLC_RENDER_TIMEOUT_SECONDS"), out var rt) ? rt : 60);
using var worker = string.IsNullOrWhiteSpace(engineCommand) ? null : new RenderWorker(engineCommand, renderTimeout);
using var workspace = publicMode ? null : new Workspace(null, worker);
if (report != null) workspace?.Open(report);
using var sessions = publicMode
    ? new Sessions(
        Environment.GetEnvironmentVariable("RDLC_WORK_DIR") ?? Path.Combine(Path.GetTempPath(), "rdlc-work"),
        Environment.GetEnvironmentVariable("RDLC_SAMPLES_DIR") ?? Path.Combine(AppContext.BaseDirectory, "samples"),
        Environment.GetEnvironmentVariable("RDLC_DEFAULT_REPORT") ?? "SalesInvoice.rdlc",
        int.TryParse(Environment.GetEnvironmentVariable("RDLC_MAX_SESSIONS"), out var ms) ? ms : 50,
        TimeSpan.FromMinutes(int.TryParse(Environment.GetEnvironmentVariable("RDLC_SESSION_IDLE_MINUTES"), out var im) ? im : 30),
        worker)
    : null;
if (worker != null)
    _ = Task.Run(async () =>
    {
        try { await worker.Invoke("warmup", new { }, TimeSpan.FromMinutes(3)); Console.WriteLine("RDLC Studio: render engine ready"); }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { Console.Error.WriteLine("engine: warmup failed: " + e.Message); }
    });

app.MapGet("/api/health", () => Results.Json(new { status = "ok", service = "rdlc-studio", mode = publicMode ? "public" : "local", engine = worker == null ? "in-process" : worker.Ready ? "ready" : "starting" }));

// This server reads and writes files: only our own page may talk to it. The token is not guessable by another web page,
// and the Host check stops DNS rebinding.
var token = Environment.GetEnvironmentVariable("RDLC_STUDIO_TOKEN") ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

app.Use(async (ctx, next) =>
{
    if (publicMode)
    {
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        ctx.Response.Headers["Referrer-Policy"] = "same-origin";
        if (ctx.Request.Path.StartsWithSegments("/rpc") || ctx.Request.Path.StartsWithSegments("/events"))
        {
            var origin = ctx.Request.Headers.Origin.FirstOrDefault();
            if (!string.IsNullOrEmpty(origin) && (!Uri.TryCreate(origin, UriKind.Absolute, out var o) || !string.Equals(o.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            ctx.Items["workspace"] = sessions!.For(ctx);
        }
        else if (ctx.Request.Path == "/" || ctx.Request.Path == "/index.html") sessions!.Id(ctx);
        await next();
        return;
    }
    if (ctx.Request.Host.Host is not ("127.0.0.1" or "localhost"))
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    if (ctx.Request.Path.StartsWithSegments("/rpc") || ctx.Request.Path.StartsWithSegments("/events"))
    {
        var given = ctx.Request.Headers["X-Rdlc-Token"].FirstOrDefault() ?? ctx.Request.Query["token"].FirstOrDefault() ?? "";
        if (!CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(token)))
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsJsonAsync(new { error = "This tab is not linked to the running server. Use the address it printed when it started." });
            return;
        }
    }
    await next();
});

var wwwroot = new[] { Path.Combine(AppContext.BaseDirectory, "wwwroot"), Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot") }.Select(Path.GetFullPath).FirstOrDefault(Directory.Exists);
if (wwwroot != null)
{
    var files = new PhysicalFileProvider(wwwroot);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files, OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });
}

app.MapPost("/rpc/{method}", async (string method, HttpContext ctx) =>
{
    JsonElement p;
    try
    {
        using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
        p = doc.RootElement.Clone();
    }
    catch (JsonException)
    {
        p = JsonSerializer.SerializeToElement(new { });
    }
    try
    {
        var ws = (ctx.Items["workspace"] as Workspace) ?? workspace!;
        var result = await Task.Run(() => ws.Handle(method, p));
        return Results.Json(result, Json.Options);
    }
    catch (Exception e)
    {
        var expected = e is EditException or IOException or InvalidOperationException or System.Xml.XmlException or UnauthorizedAccessException or JsonException;
        if (!expected) Console.Error.WriteLine(e);
        return Results.Json(new { error = expected || !publicMode ? e.Message : "Internal error." }, statusCode: e is UnauthorizedAccessException ? 403 : expected ? 400 : 500);
    }
});

app.MapGet("/events", async (HttpContext ctx) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    var ws = (ctx.Items["workspace"] as Workspace) ?? workspace!;
    var (id, reader) = ws.Subscribe();
    try
    {
        await ctx.Response.WriteAsync(": hello\n\n", ctx.RequestAborted);
        await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
        await foreach (var e in reader.ReadAllAsync(ctx.RequestAborted))
        {
            await ctx.Response.WriteAsync("data: " + JsonSerializer.Serialize(e, Json.Options) + "\n\n", ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
        }
    }
    catch (OperationCanceledException) { }
    finally
    {
        ws.Unsubscribe(id);
    }
});

await app.StartAsync();
var url = publicMode ? app.Urls.First() : $"{app.Urls.First()}/?token={token}";
Console.WriteLine("RDLC Studio: " + url);
if (browser)
{
    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
}
await app.WaitForShutdownAsync();
