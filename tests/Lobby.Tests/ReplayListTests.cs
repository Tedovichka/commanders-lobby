using System.Net.Http.Json;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lobby.Tests;

/// <summary>A lobby with the list of the replays as players get it: only those that WATCH plays.</summary>
public sealed class WatchableReplaysLobbyFactory : LobbyFactory
{
    protected override void Configure(IWebHostBuilder builder) => builder.UseSetting("Lobby:Replays:ListAll", "false");
}

public sealed class ReplayListTests : IClassFixture<WatchableReplaysLobbyFactory>
{
    private readonly WatchableReplaysLobbyFactory _factory;

    public ReplayListTests(WatchableReplaysLobbyFactory factory)
    {
        _factory = factory;
    }

    /// <summary>A replay kept by the lobby, with its notes or without.</summary>
    private async Task<Guid> AddAsync(DateTime playedAt, bool notes)
    {
        Guid matchId = Guid.NewGuid();
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
            db.Replays.Add(new ReplayRecord
            {
                MatchId = matchId, PlayedAt = playedAt, Seconds = 300, Complete = true, MapId = "alpine-assault", MapName = "Alpine Assault",
                PlayerCount = 2, Players = "[]", Accounts = "", Size = 100, StoredAt = playedAt, Build = "0a1b2c3d",
            });
            await db.SaveChangesAsync();
        }
        ReplayStore store = _factory.Services.GetRequiredService<ReplayStore>();
        Directory.CreateDirectory(Path.GetDirectoryName(store.NotesPathOf(matchId))!);
        if (notes)
            await File.WriteAllTextAsync(store.NotesPathOf(matchId), TestReplays.Notes("0a1b2c3d"));
        return matchId;
    }

    [Fact]
    public async Task OnlyTheReplaysThatWatchPlaysAreListed()
    {
        DateTime now = DateTime.UtcNow;
        Guid watchable = await AddAsync(now.AddMinutes(-3), notes: true);
        Guid noServer = await AddAsync(now.AddMinutes(-2), notes: true);
        Guid noNotes = await AddAsync(now.AddMinutes(-1), notes: false);
        ReplayStore store = _factory.Services.GetRequiredService<ReplayStore>();

        // A game server plays the build of two of them, but one has no notes, which a playback needs.
        ReplayPage page = await store.ListAsync(ReplaySort.Date, false, 0, 50, null, CancellationToken.None, r => r.MatchId != noServer);
        Assert.Equal(new[] { watchable }, page.Replays.Select(r => r.MatchId));
        Assert.Equal(1, page.Total);
        Assert.True(page.Replays.Single().CanWatch);
        Assert.DoesNotContain(page.Replays, r => r.MatchId == noNotes);

        // The site's list: no game server here plays their build, so none is listed, and the count says so.
        ReplayPage site = (await _factory.CreateClient().GetFromJsonAsync<ReplayPage>(LobbyRoutes.Replays + "?limit=100"))!;
        Assert.Empty(site.Replays);
        Assert.Equal(0, site.Total);

    }
}
