using System.Buffers;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Platform;
using Avalonia.Threading;
using Lobby.Client.ViewModels;
using Lobby.Client.Views;
using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;

namespace Lobby.Client.Services;

/// <summary>
/// Checks what a trimmed build could break: every lobby message as JSON and as a SignalR message,
/// the screens, and the calls to a lobby that need no login. Run with --self-test [lobby address].
/// </summary>
public static class SelfTest
{
    public static int Run(string? lobbyUrl)
    {
        var failures = new List<string>();
        void Check(string name, Func<bool> test)
        {
            try
            {
                if (!test())
                    failures.Add(name);
            }
            catch (Exception exception)
            {
                failures.Add($"{name}: {exception.GetType().Name}: {exception.Message}");
            }
        }

        var slot = new SlotInfo(0, SlotState.Player, Guid.NewGuid(), "Viper", Army.UsaAirForce, 2, 0, 1, true, true);
        var room = new RoomInfo(Guid.NewGuid(), "Room", "tournament-tundra", "Tournament Tundra", "local", "Viper", 1, 4, false, false,
            new RoomSettings(10000, false, true, false), new[] { slot, slot with { Index = 1, State = SlotState.Bot, Bot = BotDifficulty.Hard } });
        var match = new MatchInfo(Guid.NewGuid(), "Match", "Map", "local", MatchState.Running, new[] { "Viper", "Kodiak" }, 1, DateTimeOffset.UtcNow, false);
        var stats = new PlayerStats(1, 2, 3, 4, 5, 6, 7, 8, 9);
        var result = new MatchResult(Guid.NewGuid(), MatchState.Abandoned, new[] { new MatchPlayerResult("Viper", true, 1200, 1216, stats, null, Army.Usa, 2) }, false, true);
        var ticket = new GameTicket(Guid.NewGuid(), "127.0.0.1", 8100, "TOKEN", 1, "options", true, "map", 30);
        var map = new MapInfo("map", "Map", 32, "Folder", new[] { new MapFileInfo("Map.map", 100, "ab") });
        var me = new UserProfile(Guid.NewGuid(), "Viper", 1480, 12, 7);
        var state = new LobbyState(me, new[] { "Viper" }, new[] { room }, new[] { match }, room, ticket);
        var chat = new ChatMessage(ChatChannels.ForMatch(Guid.NewGuid()), "Viper", "gl hf", DateTimeOffset.UtcNow);
        var players = new[] { new MatchPlayerStatus("Viper", null, Army.Usa, 2, 0, MatchPlayerState.Lost) };

        // JSON as the HTTP calls use it.
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        void RoundTrip<T>(T value) => Check("json " + typeof(T).Name, () =>
            JsonSerializer.Serialize(JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, web), web), web) == JsonSerializer.Serialize(value, web));
        RoundTrip(state);
        RoundTrip(result);
        RoundTrip(new List<MapInfo> { map });
        RoundTrip(new List<RegionInfo> { new("local", "Local", "127.0.0.1", 8087) });
        RoundTrip(new AuthResponse("token", DateTimeOffset.UtcNow, me));
        RoundTrip(players);

        // The same as SignalR messages, which the hub sends and the client takes apart.
        var protocol = new JsonHubProtocol();
        void Hub<T>(string method, T value) => Check("signalr " + method, () =>
        {
            var buffer = new ArrayBufferWriter<byte>();
            protocol.WriteMessage(new InvocationMessage(method, new object?[] { value }), buffer);
            var data = new ReadOnlySequence<byte>(buffer.WrittenMemory);
            return protocol.TryParseMessage(ref data, new Binder(typeof(T)), out HubMessage? message)
                && message is InvocationMessage invocation && invocation.Arguments.Length == 1 && invocation.Arguments[0] is T back
                && JsonSerializer.Serialize(back, web) == JsonSerializer.Serialize(value, web);
        });
        Hub(nameof(ILobbyClient.RoomsChanged), (IReadOnlyList<RoomInfo>)new[] { room });
        Hub(nameof(ILobbyClient.RoomChanged), room);
        Hub(nameof(ILobbyClient.Chat), chat);
        Hub(nameof(ILobbyClient.MatchesChanged), (IReadOnlyList<MatchInfo>)new[] { match });
        Hub(nameof(ILobbyClient.GameStarting), ticket);
        Hub(nameof(ILobbyClient.MatchEnded), result);
        Hub(LobbyMethods.GetState, state);
        Hub(LobbyMethods.GetMatchPlayers, (IReadOnlyList<MatchPlayerStatus>)players);

        // The screens, drawn like in the game window.
        Check("screens", () =>
        {
            AppBuilder.Configure<App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false, FrameBufferFormat = PixelFormat.Bgra8888 })
                .SetupWithoutStarting();
            var settings = new AppSettings { ServerUrl = lobbyUrl ?? "http://127.0.0.1:5080" };
            var shell = new ShellViewModel(new LobbyApi(settings), new GameLauncher(settings), settings) { Me = me };
            var window = new MainWindow { DataContext = shell, Width = 1600, Height = 900 };
            window.Show();
            var pages = new ViewModelBase[]
            {
                shell.LoginPage, shell.Home, shell.Games, new RoomViewModel(shell, room), new LoadingViewModel(shell, ticket, room),
                new ResultsViewModel(shell, result, "Viper"), new SettingsViewModel(shell, new Dictionary<string, int>(), true),
                new MatchMenuViewModel(shell, Guid.NewGuid(), "Map", false), new MatchChatViewModel(shell, Guid.NewGuid(), false, true, shell.MatchChat),
            };
            // Every language, switched like the settings switch it, with the texts drawn anew.
            foreach (UiLanguage language in Enum.GetValues<UiLanguage>())
            {
                Loc.Instance.SetLanguage(language);
                foreach (ViewModelBase page in pages)
                {
                    shell.Page = page;
                    Dispatcher.UIThread.RunJobs();
                    using var frame = window.CaptureRenderedFrame();
                    if (frame is null)
                        return false;
                }
            }
            window.Close();
            return true;
        });

        // Every text of the client in every language.
        Check("texts", () => Strings.All.Values.All(texts => texts.Length == Enum.GetValues<UiLanguage>().Length && texts.All(t => t.Length > 0))
            && Loc.T("Room.Start") != "Room.Start");

        // A lobby, if one is given: what the login screen asks before anybody logs in.
        if (lobbyUrl is not null)
        {
            var api = new LobbyApi(new AppSettings { ServerUrl = lobbyUrl });
            // Away from the UI thread, which the calls would otherwise wait for.
            Check("lobby maps", () => Task.Run(api.GetMapsAsync).GetAwaiter().GetResult().Count > 0);
            Check("lobby regions", () => Task.Run(api.GetRegionsAsync).GetAwaiter().GetResult().Count > 0);
        }

        foreach (string failure in failures)
            Console.WriteLine("FAILED " + failure);
        Console.WriteLine(failures.Count == 0 ? "self test passed" : $"self test failed: {failures.Count}");
        return failures.Count == 0 ? 0 : 1;
    }

    private sealed class Binder : IInvocationBinder
    {
        private readonly Type _type;

        public Binder(Type type)
        {
            _type = type;
        }

        public IReadOnlyList<Type> GetParameterTypes(string methodName) => new[] { _type };

        public Type GetReturnType(string invocationId) => typeof(object);

        public Type GetStreamItemType(string streamId) => typeof(object);
    }
}
