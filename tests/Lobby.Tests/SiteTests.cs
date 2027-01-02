using System.Net;
using Lobby.Server;
using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace Lobby.Tests;

/// <summary>A lobby with a site: the web lobby at app/, the engine page at engine/, the Community Patch at patch/.</summary>
public sealed class SiteFactory : LobbyFactory
{
    public string SiteDirectory => Path.Combine(Root, "site");

    protected override void Configure(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "app"));
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "engine"));
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "patch"));
        File.WriteAllText(Path.Combine(SiteDirectory, "index.html"), "<p>site</p>");
        File.WriteAllText(Path.Combine(SiteDirectory, "app", "index.html"), "<div id=\"root\"></div>");
        File.WriteAllBytes(Path.Combine(SiteDirectory, "engine", "commanders.wasm"), new byte[] { 0, 0x61, 0x73, 0x6D });
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "engine", "39cde3a2"));
        File.WriteAllBytes(Path.Combine(SiteDirectory, "engine", "39cde3a2", "commanders.wasm"), new byte[] { 0, 0x61, 0x73, 0x6D });
        // The engine page of a game with an engine of its own, and the page that the lobby names, which has it as its base.
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "engine", "zhr-0123456789ab"));
        File.WriteAllBytes(Path.Combine(SiteDirectory, "engine", "zhr-0123456789ab", "commanders-mt.wasm"), new byte[] { 0, 0x61, 0x73, 0x6D });
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "engine", "39cde3a2-zhr"));
        File.WriteAllText(Path.Combine(SiteDirectory, "engine", "39cde3a2-zhr", "index.html"), "<base href=\"/engine/zhr-0123456789ab/\">");
        // The native engine of the build, and the library it draws through.
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "engine", "39cde3a2", "windows"));
        File.WriteAllBytes(Path.Combine(SiteDirectory, "engine", "39cde3a2", "windows", "CommandersEngine.exe"), new byte[] { (byte)'M', (byte)'Z' });
        File.WriteAllBytes(Path.Combine(SiteDirectory, "engine", "39cde3a2", "windows", "libwebgpu_dawn.dll"), new byte[] { (byte)'M', (byte)'Z', 1 });
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "app", "assets"));
        File.WriteAllText(Path.Combine(SiteDirectory, "app", "assets", "index-Ab12.js"), "let lobby;");
        File.WriteAllBytes(Path.Combine(SiteDirectory, "patch", "600_900_SuperPatch_Core.big"), new byte[] { (byte)'B', (byte)'I', (byte)'G', (byte)'F' });
        File.WriteAllText(Path.Combine(SiteDirectory, "patch", "index.json"), "{\"archives\": [\"600_900_SuperPatch_Core.big\"]}");
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "patch", "Data", "Cursors"));
        File.WriteAllBytes(Path.Combine(SiteDirectory, "patch", "Data", "Cursors", "SCCAttack7.ani"), new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
        // A mod: its index, and its archives under the folder of their version.
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "mods", "contra", "v1"));
        File.WriteAllBytes(Path.Combine(SiteDirectory, "mods", "contra", "v1", "contra-00.big"), new byte[] { (byte)'B', (byte)'I', (byte)'G', (byte)'F' });
        File.WriteAllText(Path.Combine(SiteDirectory, "mods", "contra", "v1", "mod.ini"), "Hide = Data/Scripts\n");
        File.WriteAllText(Path.Combine(SiteDirectory, "mods", "contra", "index.json"), "{\"version\": \"v1\", \"archives\": []}");
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "benchmark"));
        using (var packed = new System.IO.Compression.GZipStream(File.Create(Path.Combine(SiteDirectory, "benchmark", "battle.bin.gz")),
            System.IO.Compression.CompressionLevel.Optimal))
            packed.Write(System.Text.Encoding.ASCII.GetBytes("benchmark records"));
        // The apps, whose names stay from one version to the next.
        Directory.CreateDirectory(Path.Combine(SiteDirectory, "download", "android"));
        File.WriteAllBytes(Path.Combine(SiteDirectory, "download", "CommandersOnline.exe"), new byte[] { (byte)'M', (byte)'Z' });
        File.WriteAllBytes(Path.Combine(SiteDirectory, "download", "android", "CommandersOnline.apk"), new byte[] { (byte)'P', (byte)'K', 3, 4 });
        File.WriteAllBytes(Path.Combine(SiteDirectory, "download", "CommandersOnline-mac.dmg"), new byte[] { (byte)'k', (byte)'o', (byte)'l', (byte)'y' });
        File.WriteAllBytes(Path.Combine(SiteDirectory, "download", "CommandersOnline-mac.zip"), new byte[] { (byte)'P', (byte)'K', 3, 4 });
        File.WriteAllText(Path.Combine(SiteDirectory, "download", "index.json"), "{\"version\": \"7515b516\"}");
        builder.UseSetting("Lobby:SiteDirectory", SiteDirectory);
    }
}

public sealed class SiteTests : IClassFixture<SiteFactory>
{
    private readonly SiteFactory _factory;

    public SiteTests(SiteFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AModsIniIsServedBesideItsArchives()
    {
        // The native shell downloads it with the archives (index.json "files"): an unknown type gave a 404.
        HttpResponseMessage response = await _factory.CreateClient().GetAsync("/mods/contra/v1/mod.ini");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Hide = Data/Scripts\n", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheLibraryOfTheNativeEngineIsServedBesideIt()
    {
        // The native shell downloads every file of the engine's files.json: a .dll had no type and gave a 404,
        // which leaves the shell without an engine.
        HttpClient client = _factory.CreateClient();
        foreach (string path in new[] { "/engine/39cde3a2/windows/CommandersEngine.exe", "/engine/39cde3a2/windows/libwebgpu_dawn.dll" })
        {
            HttpResponseMessage response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(SiteCache.ForGood, response.Headers.CacheControl?.ToString());
        }
        Assert.Equal(3, (await client.GetByteArrayAsync("/engine/39cde3a2/windows/libwebgpu_dawn.dll")).Length);
    }

    [Fact]
    public async Task TheWebLobbyOpensAtItsFolder()
    {
        HttpResponseMessage response = await _factory.CreateClient().GetAsync("/app/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("root", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheFilesOfAVersionAreKeptForGoodAndTheIndexesAreAskedForAgain()
    {
        HttpClient client = _factory.CreateClient();
        // A page loaded again takes the engine of its commit, the scripts of its build and the patch archives by their hash
        // from the browser.
        foreach (string path in new[] { "/engine/39cde3a2/commanders.wasm", "/engine/zhr-0123456789ab/commanders-mt.wasm", "/app/assets/index-Ab12.js", "/patch/600_900_SuperPatch_Core.big?v=1a2b3c",
            "/mods/contra/v1/contra-00.big", "/patch/Data/Cursors/SCCAttack7.ani?v=4d5e6f" })
        {
            HttpResponseMessage kept = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
            Assert.Equal(SiteCache.ForGood, kept.Headers.CacheControl?.ToString());
        }
        // What names the versions, and a file without its version in its address, the browser asks for again.
        foreach (string path in new[] { "/app/", "/patch/index.json", "/patch/600_900_SuperPatch_Core.big", "/engine/commanders.wasm", "/engine/39cde3a2-zhr/index.html", "/mods/contra/index.json",
            "/patch/Data/Cursors/SCCAttack7.ani" })
        {
            HttpResponseMessage asked = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
            Assert.Null(asked.Headers.CacheControl);
        }
    }

    [Fact]
    public async Task TheAppsAreAskedForBeforeEachDownload()
    {
        // Cloudflare kept the APK of before 2 hours after a new one was deployed under the same name.
        HttpClient client = _factory.CreateClient();
        foreach (string path in new[] { "/download/CommandersOnline.exe", "/download/android/CommandersOnline.apk", "/download/index.json" })
        {
            HttpResponseMessage app = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, app.StatusCode);
            Assert.True(app.Headers.CacheControl?.NoCache, path);
            Assert.NotNull(app.Headers.ETag);
        }
        HttpResponseMessage apk = await client.GetAsync("/download/android/CommandersOnline.apk");
        Assert.Equal("application/vnd.android.package-archive", apk.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task TheMacAppGoesOutAsADiskImageOrAZip()
    {
        // Any device may download the app of any system, the Mac's among them: a file of the site without a
        // type gives a 404.
        HttpClient client = _factory.CreateClient();
        HttpResponseMessage image = await client.GetAsync("/download/CommandersOnline-mac.dmg");
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("application/x-apple-diskimage", image.Content.Headers.ContentType?.MediaType);
        Assert.True(image.Headers.CacheControl?.NoCache);
        HttpResponseMessage zip = await client.GetAsync("/download/CommandersOnline-mac.zip");
        Assert.Equal(HttpStatusCode.OK, zip.StatusCode);
        Assert.True(zip.Headers.CacheControl?.NoCache);
    }

    [Fact]
    public async Task TheEngineGoesOutAsWebAssembly()
    {
        HttpResponseMessage response = await _factory.CreateClient().GetAsync("/engine/commanders.wasm");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/wasm", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ARecordingOfTheBenchmarkGoesOutGzippedOrUnpacked()
    {
        // A browser takes gzip: the file goes as it is kept, and the client unpacks it.
        var gzip = new HttpRequestMessage(HttpMethod.Get, "/benchmark/battle.bin");
        gzip.Headers.AcceptEncoding.ParseAdd("gzip");
        HttpResponseMessage packed = await _factory.CreateClient().SendAsync(gzip);
        Assert.Equal(HttpStatusCode.OK, packed.StatusCode);
        Assert.Contains("gzip", packed.Content.Headers.ContentEncoding);
        // No cache hands out the recording of an earlier kit without asking.
        Assert.True(packed.Headers.CacheControl?.NoCache);
        using (var unpacked = new System.IO.Compression.GZipStream(await packed.Content.ReadAsStreamAsync(), System.IO.Compression.CompressionMode.Decompress))
        using (var reader = new StreamReader(unpacked))
            Assert.Equal("benchmark records", await reader.ReadToEndAsync());

        // One that does not gets it unpacked; a name that is not of a recording gets nothing.
        HttpResponseMessage plain = await _factory.CreateClient().GetAsync("/benchmark/battle.bin");
        Assert.Equal("benchmark records", await plain.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateClient().GetAsync("/benchmark/other.bin")).StatusCode);
    }

    [Fact]
    public async Task TheArchivesOfThePatchGoOutWithTheirIndex()
    {
        HttpClient client = _factory.CreateClient();
        HttpResponseMessage archive = await client.GetAsync("/patch/600_900_SuperPatch_Core.big");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        Assert.Equal("BIGF", await archive.Content.ReadAsStringAsync());
        HttpResponseMessage index = await client.GetAsync("/patch/index.json");
        Assert.Equal(HttpStatusCode.OK, index.StatusCode);
    }
}
