using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Lobby.Tests;

/// <summary>A lobby that takes the address of a client from X-Test-Address, for the limits of each address.</summary>
public class ReportFactory : LobbyFactory
{
    public const string AddressHeader = "X-Test-Address";

    protected override void Configure(IWebHostBuilder builder) =>
        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new TestAddress()));

    private sealed class TestAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, follow) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[AddressHeader].ToString(), out IPAddress? address))
                    context.Connection.RemoteIpAddress = address;
                return follow(context);
            });
            next(app);
        };
    }

    public async Task<HttpResponseMessage> SendReportAsync(byte[] zip, string address, string? token = null, string note = "", string? version = null)
    {
        HttpClient client = CreateClient();
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(note), ReportUpload.NoteField);
        var file = new ByteArrayContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        content.Add(file, ReportUpload.FileField, "report.zip");
        using var request = new HttpRequestMessage(HttpMethod.Post, LobbyRoutes.Reports) { Content = content };
        request.Headers.Add(AddressHeader, address);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (version is not null)
            request.Headers.Add(ReportUpload.VersionHeader, version);
        return await client.SendAsync(request);
    }

    /// <summary>Bytes that start as a zip does.</summary>
    public static byte[] Zip(int size)
    {
        byte[] bytes = new byte[size];
        Random.Shared.NextBytes(bytes);
        bytes[0] = (byte)'P';
        bytes[1] = (byte)'K';
        bytes[2] = 3;
        bytes[3] = 4;
        return bytes;
    }
}

/// <summary>Room for a few small reports only, and limits of a day that a test reaches.</summary>
public sealed class SmallReportFactory : ReportFactory
{
    public const long MaxBytes = 10000;

    protected override void Configure(IWebHostBuilder builder)
    {
        base.Configure(builder);
        builder.UseSetting("Lobby:Reports:MaxBytes", MaxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Lobby:Reports:PerMinute", "100");
        builder.UseSetting("Lobby:Reports:PerDay", "3");
        builder.UseSetting("Lobby:Reports:AnonymousPerHour", "100");
    }
}

public sealed class ReportTests : IClassFixture<ReportFactory>
{
    private readonly ReportFactory _factory;

    public ReportTests(ReportFactory factory)
    {
        _factory = factory;
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task KeepsAReportWithWhoSentIt()
    {
        AuthResponse scribe = await _factory.RegisterAsync("Scribe");
        byte[] zip = ReportFactory.Zip(3000);
        HttpResponseMessage response = await _factory.SendReportAsync(zip, "203.0.113.20", scribe.Token, "  Crashed when the match started, déjà vu.  ", "Beta v70+abc");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string id = (await response.Content.ReadFromJsonAsync<ReportResponse>())!.Id;
        Assert.Matches(@"^\d{8}-\d{6}-Scribe-[0-9a-f]{8}$", id);
        Assert.Equal(zip, await File.ReadAllBytesAsync(Path.Combine(_factory.ReportsDirectory, id + ".zip")));
        string json = await File.ReadAllTextAsync(Path.Combine(_factory.ReportsDirectory, id + ".json"));
        // For people to read, accented letters too.
        Assert.Contains("déjà vu", json);
        ReportInfo info = JsonSerializer.Deserialize<ReportInfo>(json, Web)!;
        Assert.Equal(id, info.Id);
        Assert.Equal(scribe.User.Id, info.UserId);
        Assert.Equal("Scribe", info.Login);
        Assert.Equal("203.0.113.20", info.Address);
        Assert.Equal("Beta v70+abc", info.ClientVersion);
        Assert.Equal("Crashed when the match started, déjà vu.", info.Note);
        Assert.Equal(3000, info.Size);

        // Without a sign-in, and a note cut to its length.
        response = await _factory.SendReportAsync(ReportFactory.Zip(100), "203.0.113.21", note: new string('x', 5000));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        id = (await response.Content.ReadFromJsonAsync<ReportResponse>())!.Id;
        Assert.Contains("-anon-", id);
        info = JsonSerializer.Deserialize<ReportInfo>(await File.ReadAllTextAsync(Path.Combine(_factory.ReportsDirectory, id + ".json")), Web)!;
        Assert.Null(info.UserId);
        Assert.Null(info.Login);
        Assert.Equal("203.0.113.21", info.Address);
        Assert.Equal(ReportUpload.MaxNoteLength, info.Note.Length);
    }

    [Fact]
    public async Task TakesOnlyAZipOfUpTo16Megabytes()
    {
        HttpResponseMessage notZip = await _factory.SendReportAsync("not a zip at all"u8.ToArray(), "203.0.113.30");
        Assert.Equal(HttpStatusCode.BadRequest, notZip.StatusCode);
        Assert.Equal("invalid_report", (await notZip.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);

        using var request = new HttpRequestMessage(HttpMethod.Post, LobbyRoutes.Reports) { Content = new ByteArrayContent(ReportFactory.Zip(100)) };
        request.Headers.Add(ReportFactory.AddressHeader, "203.0.113.31");
        Assert.Equal(HttpStatusCode.BadRequest, (await _factory.CreateClient().SendAsync(request)).StatusCode);

        HttpResponseMessage large = await _factory.SendReportAsync(ReportFactory.Zip((int)ReportUpload.MaxBytes + 1), "203.0.113.32");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _factory.SendReportAsync(ReportFactory.Zip((int)ReportUpload.MaxBytes), "203.0.113.33")).StatusCode);
    }

    [Fact]
    public async Task LimitsHowOftenReportsCome()
    {
        // A player: one a minute.
        AuthResponse herald = await _factory.RegisterAsync("Herald");
        Assert.Equal(HttpStatusCode.OK, (await _factory.SendReportAsync(ReportFactory.Zip(100), "203.0.113.40", herald.Token)).StatusCode);
        HttpResponseMessage again = await _factory.SendReportAsync(ReportFactory.Zip(100), "203.0.113.41", herald.Token);
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
        Assert.Equal("too_many_reports", (await again.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);

        // Without a sign-in: three an hour from an address, an IPv6 one by its /64 network.
        for (int i = 0; i < 3; ++i)
            Assert.Equal(HttpStatusCode.OK, (await _factory.SendReportAsync(ReportFactory.Zip(100), "2001:db8:5:6::" + (i + 1))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await _factory.SendReportAsync(ReportFactory.Zip(100), "2001:db8:5:6:aaaa::9")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _factory.SendReportAsync(ReportFactory.Zip(100), "2001:db8:5:7::1")).StatusCode);
    }
}

public sealed class ReportStorageTests : IClassFixture<SmallReportFactory>
{
    private readonly SmallReportFactory _factory;

    public ReportStorageTests(SmallReportFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LimitsTheReportsOfAPlayerPerDay()
    {
        AuthResponse courier = await _factory.RegisterAsync("Courier");
        for (int i = 0; i < 3; ++i)
            Assert.Equal(HttpStatusCode.OK, (await _factory.SendReportAsync(ReportFactory.Zip(100), "203.0.113.50", courier.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await _factory.SendReportAsync(ReportFactory.Zip(100), "203.0.113.50", courier.Token)).StatusCode);
    }

    [Fact]
    public async Task TheOldestReportsGoWhenTheFolderIsFull()
    {
        var ids = new List<string>();
        for (int i = 0; i < 5; ++i)
        {
            HttpResponseMessage response = await _factory.SendReportAsync(ReportFactory.Zip(4000), "203.0.113.60");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            ids.Add((await response.Content.ReadFromJsonAsync<ReportResponse>())!.Id);
        }
        long total = Directory.EnumerateFiles(_factory.ReportsDirectory).Sum(f => new FileInfo(f).Length);
        Assert.True(total <= SmallReportFactory.MaxBytes, $"The reports take {total} bytes.");
        Assert.False(File.Exists(Path.Combine(_factory.ReportsDirectory, ids[0] + ".zip")));
        Assert.False(File.Exists(Path.Combine(_factory.ReportsDirectory, ids[0] + ".json")));
        Assert.True(File.Exists(Path.Combine(_factory.ReportsDirectory, ids[^1] + ".zip")));
        Assert.True(File.Exists(Path.Combine(_factory.ReportsDirectory, ids[^1] + ".json")));
    }
}
