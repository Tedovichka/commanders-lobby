using Lobby.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lobby.Tests;

/// <summary>A lobby whose games show their end before the results (EndShowSeconds 10), on a clock that its tests move ahead.</summary>
public sealed class EndShowLobbyFactory : LobbyFactory
{
    public MovableClock Clock { get; } = new();

    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Lobby:GameServer:EndShowSeconds", "10");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }
}

/// <summary>
/// The end of a game shows on before the results, as the original game shows it: the window of victory or defeat after
/// 6 seconds, the engine leaving after 10. A room that ends quickly, and a player who left the game, get them at once.
/// </summary>
public sealed class EndShowTests : IClassFixture<EndShowLobbyFactory>
{
    private readonly EndShowLobbyFactory _factory;

    public EndShowTests(EndShowLobbyFactory factory)
    {
        _factory = factory;
    }

    /// <summary>The person of slot 0 against the bot of slot 1, as the game server writes it.</summary>
    private static string Status(bool gameOver, bool humanDefeated, bool inGame) =>
        "{\"state\":\"running\",\"logicFrame\":900,\"gameOver\":" + (gameOver ? "true" : "false") + ",\"pauseSecondsLeft\":0,\"spectators\":0," +
        "\"slots\":[{\"slot\":0,\"connected\":" + (inGame ? "true" : "false") + ",\"lost\":false,\"waiting\":false,\"inGame\":" + (inGame ? "true" : "false") +
        ",\"defeated\":" + (humanDefeated ? "true" : "false") + ",\"victorious\":" + (gameOver && !humanDefeated ? "true" : "false") + "}]," +
        "\"players\":[{\"slot\":0,\"defeated\":" + (humanDefeated ? "true" : "false") + ",\"victorious\":" + (gameOver && !humanDefeated ? "true" : "false") +
        ",\"score\":100,\"moneyEarned\":0,\"moneySpent\":2000,\"unitsBuilt\":0,\"unitsLost\":0,\"unitsDestroyed\":0,\"buildingsBuilt\":1,\"buildingsLost\":0,\"buildingsDestroyed\":0}," +
        "{\"slot\":1,\"defeated\":" + (humanDefeated ? "false" : "true") + ",\"victorious\":" + (humanDefeated ? "true" : "false") +
        ",\"score\":200,\"moneyEarned\":0,\"moneySpent\":4000,\"unitsBuilt\":1,\"unitsLost\":0,\"unitsDestroyed\":0,\"buildingsBuilt\":1,\"buildingsLost\":0,\"buildingsDestroyed\":0}]}";

    private async Task<(HubConnection Hub, TaskCompletionSource<MatchResult> Ended, string Directory)> StartAgainstABotAsync(string login, bool quickEnd)
    {
        AuthResponse host = await _factory.RegisterAsync(login);
        HubConnection hub = await _factory.ConnectAsync(host.Token);
        TaskCompletionSource<GameTicket> ticket = Wait.On<GameTicket>(hub, nameof(ILobbyClient.GameStarting));
        TaskCompletionSource<MatchResult> ended = Wait.On<MatchResult>(hub, nameof(ILobbyClient.MatchEnded));
        RoomInfo room = await hub.InvokeAsync<RoomInfo>(LobbyMethods.CreateRoom,
            new CreateRoomRequest(login, "tournament-tundra", "local", null, new RoomSettings(Rated: false, QuickEnd: quickEnd)));
        Assert.Equal(quickEnd, room.Settings.QuickEnd);
        await hub.InvokeAsync<RoomInfo>(LobbyMethods.SetBot, 1, BotDifficulty.Hard);
        await hub.InvokeAsync<Guid>(LobbyMethods.StartGame);
        await Wait.ForAsync(ticket);
        (string _, string directory) = _factory.Launcher.Launches.Last();
        return (hub, ended, directory);
    }

    /// <summary>A few polls of the lobby (one a second) go by without the results.</summary>
    private static async Task NoResultYetAsync(TaskCompletionSource<MatchResult> ended)
    {
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        Assert.False(ended.Task.IsCompleted, "the results came before the end of the game was shown");
    }

    [Fact]
    public async Task AVictoryShowsItsEndBeforeTheResults()
    {
        (HubConnection hub, TaskCompletionSource<MatchResult> ended, string directory) = await StartAgainstABotAsync("ShowsVictory", quickEnd: false);
        await using HubConnection _ = hub;
        File.WriteAllText(Path.Combine(directory, "server.status.json"), Status(gameOver: true, humanDefeated: false, inGame: true));
        await NoResultYetAsync(ended);

        _factory.Clock.Advance(TimeSpan.FromSeconds(11));
        MatchResult result = await Wait.ForAsync(ended);
        Assert.Equal(MatchState.Finished, result.State);
        Assert.True(Assert.Single(result.Players, p => p.Bot is null).Won);
    }

    [Fact]
    public async Task ADefeatByABotShowsItsEndBeforeTheResults()
    {
        (HubConnection hub, TaskCompletionSource<MatchResult> ended, string directory) = await StartAgainstABotAsync("ShowsDefeat", quickEnd: false);
        await using HubConnection _ = hub;
        // The bot plays on: the game is not over, but the only person in it is beaten.
        File.WriteAllText(Path.Combine(directory, "server.status.json"), Status(gameOver: false, humanDefeated: true, inGame: true));
        await NoResultYetAsync(ended);

        _factory.Clock.Advance(TimeSpan.FromSeconds(11));
        MatchResult result = await Wait.ForAsync(ended);
        Assert.Equal(MatchState.Finished, result.State);
        Assert.False(Assert.Single(result.Players, p => p.Bot is null).Won);
    }

    [Fact]
    public async Task ARoomThatEndsQuicklyShowsTheResultsAtOnce()
    {
        (HubConnection hub, TaskCompletionSource<MatchResult> ended, string directory) = await StartAgainstABotAsync("EndsQuickly", quickEnd: true);
        await using HubConnection _ = hub;
        File.WriteAllText(Path.Combine(directory, "server.status.json"), Status(gameOver: true, humanDefeated: false, inGame: true));
        MatchResult result = await Wait.ForAsync(ended, seconds: 5);
        Assert.Equal(MatchState.Finished, result.State);
    }

    [Fact]
    public async Task AWinnerWhoseEngineLeavesAfterTheEndStillWins()
    {
        (HubConnection hub, TaskCompletionSource<MatchResult> ended, string directory) = await StartAgainstABotAsync("WinnerLeaves", quickEnd: false);
        await using HubConnection _ = hub;
        File.WriteAllText(Path.Combine(directory, "server.status.json"), Status(gameOver: true, humanDefeated: false, inGame: true));
        await NoResultYetAsync(ended);

        // His engine leaves once the end has shown, and the game server marks one who leaves defeated, the winner too.
        File.WriteAllText(Path.Combine(directory, "server.status.json"), Status(gameOver: true, humanDefeated: false, inGame: false)
            .Replace("\"defeated\":false,\"victorious\":true", "\"defeated\":true,\"victorious\":true"));
        MatchResult result = await Wait.ForAsync(ended, seconds: 5);
        Assert.Equal(MatchState.Finished, result.State);
        Assert.True(Assert.Single(result.Players, p => p.Bot is null).Won);
    }

    [Fact]
    public async Task APlayerWhoLeftTheGameGetsTheResultsAtOnce()
    {
        (HubConnection hub, TaskCompletionSource<MatchResult> ended, string directory) = await StartAgainstABotAsync("LeftAtTheEnd", quickEnd: false);
        await using HubConnection _ = hub;
        File.WriteAllText(Path.Combine(directory, "server.status.json"), Status(gameOver: true, humanDefeated: false, inGame: true));
        await NoResultYetAsync(ended);

        // He pressed EXIT on the window of the end, or surrendered: no one watches the end any more.
        File.WriteAllText(Path.Combine(directory, "server.status.json"), Status(gameOver: true, humanDefeated: false, inGame: false));
        MatchResult result = await Wait.ForAsync(ended, seconds: 5);
        Assert.Equal(MatchState.Finished, result.State);
    }
}
