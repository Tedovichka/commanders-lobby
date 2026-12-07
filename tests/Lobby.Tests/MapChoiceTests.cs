using System.Net.Http.Json;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Lobby.Tests;

/// <summary>
/// What the choice of a map shows of each map: its section (the game's, ours, defense, coop, community), the size of
/// its field, its place in the catalog and the matches played on it lately; and the maps a player marks, which his
/// account keeps.
/// </summary>
public sealed class MapChoiceTests : IClassFixture<AodLobbyFactory>
{
    private readonly AodLobbyFactory _factory;

    public MapChoiceTests(AodLobbyFactory factory)
    {
        _factory = factory;
    }

    private async Task<List<MapInfo>> MapsAsync() => (await _factory.CreateClient().GetFromJsonAsync<List<MapInfo>>(LobbyRoutes.Maps))!;

    [Fact]
    public async Task EachMapIsInItsSectionWithItsField()
    {
        List<MapInfo> maps = await MapsAsync();
        MapInfo desert = maps.Single(m => m.Id == "tournament-desert");
        Assert.Equal(MapKinds.Official, desert.Kind);
        Assert.Equal(new[] { 204, 270 }, desert.Field);
        // A custom map with a bot of its own is defense, one of two sides made for the lobby ours.
        Assert.Equal(MapKinds.Defense, maps.Single(m => m.Id == AodLobbyFactory.Massacre).Kind);
        MapInfo station = maps.Single(m => m.Id == LobbyFactory.CustomMapId);
        Assert.Equal(MapKinds.Own, station.Kind);
        // A map that came into the catalog later has a later place.
        Assert.True(station.Order > desert.Order);
        Assert.All(maps, m => Assert.Contains(m.Kind, MapKinds.All));
    }

    [Fact]
    public async Task TheListCountsTheMatchesPlayedOnEachMapLately()
    {
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            LobbyDb db = scope.ServiceProvider.GetRequiredService<LobbyDb>();
            DateTime now = DateTime.UtcNow;
            db.Matches.AddRange(
                new MatchRecord { Id = Guid.NewGuid(), MapId = "golden-oasis", CreatedAt = now.AddHours(-1), StartedAt = now.AddHours(-1) },
                new MatchRecord { Id = Guid.NewGuid(), MapId = "golden-oasis", CreatedAt = now.AddDays(-2), StartedAt = now.AddDays(-2) },
                // Long ago, and one that never started: neither counts.
                new MatchRecord { Id = Guid.NewGuid(), MapId = "golden-oasis", CreatedAt = now.AddDays(-40), StartedAt = now.AddDays(-40) },
                new MatchRecord { Id = Guid.NewGuid(), MapId = "golden-oasis", CreatedAt = now.AddHours(-1) });
            await db.SaveChangesAsync();
        }
        List<MapInfo> maps = await MapsAsync();
        Assert.Equal(2, maps.Single(m => m.Id == "golden-oasis").Plays);
        Assert.Equal(0, maps.Single(m => m.Id == "bitter-winter").Plays);
    }

    [Fact]
    public async Task ThePlayerKeepsTheMapsHeMarks()
    {
        AuthResponse player = await _factory.RegisterAsync("MarksMaps");
        await using HubConnection hub = await _factory.ConnectAsync(player.Token);
        Assert.Empty(await hub.InvokeAsync<List<string>>(LobbyMethods.GetFavoriteMaps));
        await hub.InvokeAsync<List<string>>(LobbyMethods.SetFavoriteMap, "tournament-desert", true);
        Assert.Equal(new[] { "tournament-desert", AodLobbyFactory.Massacre },
            await hub.InvokeAsync<List<string>>(LobbyMethods.SetFavoriteMap, AodLobbyFactory.Massacre, true));
        // Marked again it goes last; taken away it is gone.
        Assert.Equal(new[] { AodLobbyFactory.Massacre, "tournament-desert" },
            await hub.InvokeAsync<List<string>>(LobbyMethods.SetFavoriteMap, "tournament-desert", true));
        Assert.Equal(new[] { "tournament-desert" }, await hub.InvokeAsync<List<string>>(LobbyMethods.SetFavoriteMap, AodLobbyFactory.Massacre, false));

        // A map the catalog has not is refused.
        HubException refused = await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync<List<string>>(LobbyMethods.SetFavoriteMap, "no-such-map", true));
        Assert.Contains("unknown_map", refused.Message);

        // Another session of the same player has them.
        HttpResponseMessage login = await _factory.CreateClient().PostAsJsonAsync(LobbyRoutes.Login, new LoginRequest("MarksMaps", "correct horse"));
        AuthResponse again = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        await using HubConnection other = await _factory.ConnectAsync(again.Token);
        Assert.Equal(new[] { "tournament-desert" }, await other.InvokeAsync<List<string>>(LobbyMethods.GetFavoriteMaps));
    }
}
