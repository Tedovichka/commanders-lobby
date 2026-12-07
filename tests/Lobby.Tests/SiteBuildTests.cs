using Lobby.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Lobby.Tests;

/// <summary>The build of the web lobby that the service gives out, which pages of another build are sent away for.</summary>
public sealed class SiteBuildTests : IDisposable
{
    private readonly string _site = Path.Combine(Path.GetTempPath(), "lobby-site-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_site))
            Directory.Delete(_site, recursive: true);
    }

    private SiteBuild Build(bool desktop = false) =>
        new(Options.Create(new LobbyOptions { SiteDirectory = _site, AllowDesktopClients = desktop }));

    private static HttpContext Request(string? build)
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("play.example.net");
        if (build is not null)
            context.Request.Headers[SiteBuild.Header] = build;
        return context;
    }

    [Fact]
    public void TheDesktopClientIsToldToPlayInTheBrowserAndAnOldPageToReload()
    {
        Directory.CreateDirectory(Path.Combine(_site, "app"));
        File.WriteAllText(Path.Combine(_site, "app", "index.html"),
            """<script type="module" crossorigin src="/app/assets/index-bSlAXAYT.js"></script>""");
        SiteBuild site = Build();
        Assert.Null(site.Refusal(Request("/app/assets/index-bSlAXAYT.js")));
        var desktop = site.Refusal(Request(null));
        Assert.Equal("desktop_retired", desktop?.Code);
        Assert.Contains("https://play.example.net/app/", desktop?.Message);
        Assert.Equal("site_updated", site.Refusal(Request("/app/assets/index-CEtwU4W1.js"))?.Code);

        // Where desktop clients are let in, as for the native client of measurements, a page of another build still goes.
        SiteBuild open = Build(desktop: true);
        Assert.Null(open.Refusal(Request(null)));
        Assert.True(open.Takes(null));
        Assert.Equal("site_updated", open.Refusal(Request("/app/assets/index-CEtwU4W1.js"))?.Code);
    }

    [Fact]
    public void APageOfAnotherBuildOrOfNoneIsSentAway()
    {
        Directory.CreateDirectory(Path.Combine(_site, "app"));
        File.WriteAllText(Path.Combine(_site, "app", "index.html"),
            """<script type="module" crossorigin src="/app/assets/index-bSlAXAYT.js"></script>""");
        SiteBuild site = Build();
        Assert.Equal("/app/assets/index-bSlAXAYT.js", site.Current);
        Assert.True(site.Takes("/app/assets/index-bSlAXAYT.js"));
        Assert.False(site.Takes("/app/assets/index-CEtwU4W1.js"));
        Assert.False(site.Takes(""));
        Assert.False(site.Takes(null));

        // Another site put in place without starting the service again: its pages stay.
        File.WriteAllText(Path.Combine(_site, "app", "index.html"),
            """<script type="module" crossorigin src="/app/assets/index-CEtwU4W1.js"></script>""");
        File.SetLastWriteTimeUtc(Path.Combine(_site, "app", "index.html"), DateTime.UtcNow.AddMinutes(1));
        Assert.True(site.Takes("/app/assets/index-CEtwU4W1.js"));
        Assert.False(site.Takes("/app/assets/index-bSlAXAYT.js"));
    }

    [Fact]
    public void WithoutASiteEveryPageStays()
    {
        SiteBuild site = Build();
        Assert.Null(site.Current);
        Assert.True(site.Takes(null));
        Assert.True(site.Takes("/app/assets/index-anything.js"));
    }
}
