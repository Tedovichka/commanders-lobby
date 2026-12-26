using System.Threading.RateLimiting;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

// The replays that games left in the folders of a node go to the lobby (ReplayUploader).
if (args.Contains(ReplayUploader.Switch))
{
    Environment.ExitCode = await ReplayUploader.RunAsync(args, Console.Out);
    return;
}

// The server kit is also a game node, which runs game servers for a lobby elsewhere (GameNode.cs).
if (args.Contains(GameNode.Switch))
{
    await GameNode.RunAsync(args.Where(a => a != GameNode.Switch).ToArray());
    return;
}

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<LobbyOptions>(builder.Configuration.GetSection(LobbyOptions.Section));
builder.Services.PostConfigure<LobbyOptions>(NodeKeys.AddKeyFile);
builder.Services.AddDbContext<LobbyDb>((services, options) =>
{
    DatabaseOptions database = services.GetRequiredService<IOptions<LobbyOptions>>().Value.Database;
    if (string.Equals(database.Provider, "Postgres", StringComparison.OrdinalIgnoreCase))
        options.UseNpgsql(database.ConnectionString);
    else
        options.UseSqlite(database.ConnectionString);
});
builder.Services.AddSingleton(TimeProvider.System);
// The tunnels of the players and the broadcasts run until their requests end, which a stop would wait for up to the
// 30 s of the host. They come back by themselves to the service that starts again: they are cut after 5 s.
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(5));
builder.Services.AddScoped<SessionService>();
builder.Services.AddSingleton<LoginAttempts>();
builder.Services.AddSingleton<PasswordSlots>();
builder.Services.AddSingleton<Catalog>();
builder.Services.AddSingleton<GameCatalog>();
builder.Services.AddSingleton<ChatHistory>();
builder.Services.AddSingleton<BanList>();
builder.Services.AddResponseCompression(compression =>
{
    compression.EnableForHttps = true;
    compression.MimeTypes = new[] { "application/octet-stream" };
});
builder.Services.AddSingleton<RoomManager>();
builder.Services.AddSingleton<PresenceTracker>();
builder.Services.AddSingleton<ActiveClients>();
builder.Services.AddSingleton<SiteBuild>();
builder.Services.AddSingleton<MatchManager>();
builder.Services.AddSingleton<NodeRegistry>();
builder.Services.AddSingleton<BroadcastRelay>();
builder.Services.AddSingleton<GameTunnel>();
builder.Services.AddHostedService<BroadcastPump>();
builder.Services.AddGameServerLauncher(builder.Configuration);
builder.Services.AddHostedService<MatchMonitor>();
builder.Services.AddHostedService<PingService>();
// The reports of problems that players send from the client.
builder.Services.AddSingleton<ReportStore>();
builder.Services.AddSingleton<ReportLimiter>();
// The replays of the games, which the nodes send.
builder.Services.AddSingleton<ReplayStore>();

builder.Services.AddAuthentication(SessionAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorization();
// The players' calls of the lobby hub go through the limits of each player (HubCallLimiter); those of the nodes do not.
builder.Services.AddSingleton<HubCallLimiter>();
builder.Services.AddSignalR().AddHubOptions<LobbyHub>(hub => hub.AddFilter<HubCallLimiter>());
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // With the code that the client shows in its language.
    limiter.OnRejected = (context, stop) => new ValueTask(context.HttpContext.Response.WriteAsJsonAsync(
        new ErrorResponse("too_many_requests", "Too many requests. Try again in a minute."), stop));
    limiter.AddPolicy(AuthEndpoints.RateLimitPolicy, context =>
    {
        int perMinute = context.RequestServices.GetRequiredService<IOptions<LobbyOptions>>().Value.AuthRequestsPerMinute;
        return RateLimitPartition.GetFixedWindowLimiter(ClientAddress.Of(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = perMinute,
            Window = TimeSpan.FromMinutes(1),
        });
    });
});

// The direct way of the tunnels: a TLS port of its own beside the usual address (DirectEndpoint).
DirectOptions directOptions = builder.Configuration.GetSection(LobbyOptions.Section).GetSection("Direct").Get<DirectOptions>() ?? new DirectOptions();
DirectEndpoint direct = DirectEndpoint.Create(directOptions, builder.Environment.ContentRootPath,
    LoggerFactory.Create(logging => logging.AddConsole()).CreateLogger<DirectEndpoint>());
builder.Services.AddSingleton(direct);
if (direct.Port > 0)
{
    string[] urls = (builder.Configuration["urls"] ?? "http://localhost:5000").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        // Listening in code replaces the urls of the configuration, so they are listened to here as well.
        foreach (string url in urls)
            DirectEndpoint.Listen(kestrel, url);
        kestrel.ListenAnyIP(direct.Port, listen => listen.UseHttps(direct.Certificate!));
    });
}

WebApplication app = builder.Build();

using (IServiceScope scope = app.Services.CreateScope())
{
    // The schema is created on the first start; the tables that came later are added to a database that has not got them.
    LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
    db.Database.EnsureCreated();
    db.AddLaterTables();
    app.Services.GetRequiredService<BanList>().Load(db);
}
await app.Services.GetRequiredService<MatchManager>().LoadAsync(app.Services.GetRequiredService<Catalog>());

app.UseResponseCompression();
app.UseRateLimiter();
// The site isolated from other origins, for the engine with threads in the browser (LobbyOptions.CrossOriginIsolation):
// a SharedArrayBuffer is the browser's only for a page whose top has COOP same-origin and COEP, and whose frames and
// workers have COEP too. COEP credentialless, not require-corp: the scripts and images of other origins that the pages
// do take, none of which says Cross-Origin-Resource-Policy, come without cookies instead of being blocked (the beacon of
// Cloudflare's analytics, which Cloudflare puts into every page, and the icon of the Discord server on the front page:
// v242 blocked both). Chromium and Firefox isolate the page so; a browser without credentialless, as
// Safari, does not, and its engine runs without threads.
if (builder.Configuration.GetSection(LobbyOptions.Section).GetValue(nameof(LobbyOptions.CrossOriginIsolation), true))
{
    app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
            context.Response.Headers["Cross-Origin-Embedder-Policy"] = "credentialless";
            return Task.CompletedTask;
        });
        await next(context);
    });
}
// The tunnels of the games, and SignalR; a ping now and then keeps a proxy from closing a quiet one.
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.Use(async (context, next) =>
{
    if (direct.Carried(context) && !DirectEndpoint.Serves(context.Request.Path))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next(context);
});
app.UseNodeKeys();
app.UseAuthentication();
app.UseAuthorization();

app.MapAuth();
app.MapGet(LobbyRoutes.Regions, (Catalog catalog, IOptions<LobbyOptions> options) =>
    catalog.Regions.Select(r => new RegionInfo(r.Id, r.Name, r.PingHost, r.PingPort, options.Value.GameServer.Tunnel ? LobbyRoutes.Ping : "")).ToList());
app.MapGet(LobbyRoutes.Ping, () => Results.NoContent());
app.MapGet(LobbyRoutes.Status, (MatchManager matches, PresenceTracker presence) => matches.Status(presence.Online().Count));
app.MapGet(LobbyRoutes.Games, GameCounts.ListAsync);
// The maps of the games this lobby offers: not those of a mod for test stands only. Each with the matches played on it
// in the last 30 days, for the choice of a map to put the most played first.
app.MapGet(LobbyRoutes.Maps, async (Catalog catalog, GameCatalog games, LobbyDb db, TimeProvider time) =>
{
    DateTime since = time.GetUtcNow().UtcDateTime - TimeSpan.FromDays(30);
    Dictionary<string, int> plays = (await db.Matches.Where(m => m.CreatedAt >= since && m.StartedAt != null)
        .GroupBy(m => m.MapId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync()).ToDictionary(p => p.Key, p => p.Count);
    return catalog.Maps.Where(m => m.Games is null || m.Games.Any(g => games.Find(g) is not null))
        .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
        .Select(m => catalog.InfoOf(m) with { Plays = plays.GetValueOrDefault(m.Id) }).ToList();
});
// The files of a custom map, for clients that do not have it yet. Maps compress well, so they go out gzipped.
app.MapGet(LobbyRoutes.MapFile, (string id, string name, Catalog catalog) =>
    catalog.FilesOf(id).FirstOrDefault(f => f.Name == name) is CustomMapFile file
        ? Results.File(file.Path, "application/octet-stream")
        : Results.NotFound());
app.MapReports();
app.MapReplays();
app.MapHub<LobbyHub>(LobbyRoutes.Hub);
// The broadcasts of the games: game servers send theirs, spectators watch them late.
app.MapPost("/relay/{matchId:guid}", (Guid matchId, HttpContext context, BroadcastRelay relay) => relay.UploadAsync(matchId, context));
app.MapGet("/relay/{matchId:guid}/watch/{userId:guid}", (Guid matchId, Guid userId, HttpContext context, BroadcastRelay relay) =>
    relay.WatchAsync(matchId, userId, context));
// The orders of the spectator of the playback of a replay, beside its broadcast, with the same ticket. A GET, which the shell
// of the desktop app passes on as it does the broadcast.
app.MapGet("/relay/{matchId:guid}/control/{userId:guid}", async (Guid matchId, Guid userId, int? paused, int? speed, long? seek, HttpContext context,
    MatchManager matches) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (paused is not (0 or 1))
        return Results.StatusCode(StatusCodes.Status400BadRequest);
    int status = await matches.ControlPlaybackAsync(matchId, userId, context.Request.Headers[BroadcastRelay.TicketHeader].ToString(), paused == 1,
        speed ?? 1, seek);
    return status == StatusCodes.Status204NoContent ? Results.NoContent() : Results.StatusCode(status);
});
// The games of the players, when they go through this service.
app.Map(LobbyRoutes.ConnectionProbe, ConnectionProbe.RunAsync);
app.Map(LobbyRoutes.GameTunnel, (Guid matchId, HttpContext context, GameTunnel tunnel) => tunnel.RunAsync(matchId, context));
// The game nodes: their hub, and their WebSockets for the tunnels of the players and the broadcasts of the games.
app.MapHub<NodeHub>(NodeRoutes.Hub);
app.Map(NodeRoutes.Tunnel, (Guid tunnelId, HttpContext context, NodeRegistry nodes) => nodes.AcceptTunnelAsync(tunnelId, context));
app.Map(NodeRoutes.Broadcast, (Guid matchId, HttpContext context, BroadcastRelay relay) => NodeRegistry.AcceptBroadcastAsync(matchId, context, relay));
// The site, when there is one: the page at the root, its files, and the archive for the players.
string site = app.Services.GetRequiredService<IOptions<LobbyOptions>>().Value.SiteDirectory;
if (site.Length > 0 && Directory.Exists(site))
{
    // The recordings of the benchmark, which the site has only gzipped, as site/benchmark/<name>.bin.gz (BenchmarkFiles).
    string siteRoot = Path.GetFullPath(site);
    app.MapGet(BenchmarkFiles.Route, (string name, HttpContext context) => BenchmarkFiles.Get(name, context, siteRoot));
    var files = new PhysicalFileProvider(Path.GetFullPath(site));
    // The archives of the Community Patch that the game in the browser loads from site/patch.
    var types = new FileExtensionContentTypeProvider();
    types.Mappings[".big"] = "application/octet-stream";
    // A mod's mod.ini beside its archives (site/mods/<id>/<version>/), which the native shell downloads: without a
    // type the files of the site give a 404 for it.
    types.Mappings[".ini"] = "text/plain";
    // The cursors of the Community Patch (site/patch/Data/Cursors), loose files that the engine reads from the folder of
    // -mod: its force attack on the ground is SCCAttack7.ani, which no game folder has.
    types.Mappings[".ani"] = "application/octet-stream";
    // The app for Android (site/download/android/CommandersOnline.apk), which an Android browser installs only with its own
    // type: without one the files of the site give a 404 for it.
    types.Mappings[".apk"] = "application/vnd.android.package-archive";
    // The app for the Mac, should its kit put it on the site as a disk image (a .zip has a type of its own already).
    types.Mappings[".dmg"] = "application/x-apple-diskimage";
    // The library of WebGPU of the native engine's own device (site/engine/<commit>/windows/libwebgpu_dawn.dll), which the
    // native shell downloads with the engine, as every file of its files.json: without a type the files of the site give
    // a 404 for it, and the shell then has no engine to start.
    types.Mappings[".dll"] = "application/octet-stream";
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ContentTypeProvider = types, OnPrepareResponse = SiteCache.Prepare });
}
else
{
    app.MapGet("/", () => "Commanders Online");
}

app.Run();

/// <summary>Lets the tests start the service in memory.</summary>
public partial class Program
{
}
