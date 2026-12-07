using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Avalonia.Threading;
using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace Lobby.Client.Services;

/// <summary>An error of the lobby, with a message for the player.</summary>
public sealed class LobbyApiException : Exception
{
    public LobbyApiException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }


    /// <summary>The error of a code of the lobby service, in the language of the client when it knows the code.</summary>
    public static LobbyApiException FromCode(string code, string fallback) =>
        new(code, Loc.TryT("Error." + code, out string? text) ? text : fallback);
}

/// <summary>The lobby service as the views see it. The screenshots use a stand-in without a server.</summary>
public interface ILobbyApi
{
    event Action<IReadOnlyList<RoomInfo>>? RoomsChanged;
    event Action<RoomInfo>? RoomChanged;
    event Action<Guid>? RoomClosed;
    event Action<ChatMessage>? Chat;
    event Action<IReadOnlyList<string>>? PresenceChanged;
    event Action<IReadOnlyList<MatchInfo>>? MatchesChanged;
    event Action<GameTicket>? GameStarting;
    event Action<MatchInfo>? MatchChanged;
    event Action<MatchResult>? MatchEnded;
    event Action<ServerCapacity>? ServersChanged;
    event Action<bool>? ConnectionChanged;

    Task<bool> IsServerOnlineAsync();
    Task<IReadOnlyList<RegionInfo>> GetRegionsAsync();
    Task<IReadOnlyList<MapInfo>> GetMapsAsync();

    /// <summary>Copies a file of a custom map into destination, reporting the bytes so far.</summary>
    Task DownloadMapFileAsync(string mapId, string fileName, Stream destination, IProgress<long>? progress);
    Task<AuthResponse> LoginAsync(string login, string password, bool remember);
    Task<AuthResponse> RegisterAsync(string login, string password);
    Task ConnectAsync(string token);
    Task LogoutAsync();
    Task<LobbyState> GetStateAsync();
    Task<RoomInfo> CreateRoomAsync(CreateRoomRequest request);
    Task<RoomInfo> JoinRoomAsync(Guid roomId, string? password);
    Task LeaveRoomAsync();
    Task<RoomInfo> ChangeSlotAsync(SlotChange change);
    Task<RoomInfo> SetReadyAsync(bool ready);
    Task<RoomInfo> SetBotAsync(int slot, BotDifficulty? difficulty);
    Task<RoomInfo> SetMapAsync(string mapId);
    Task<RoomInfo> SetSettingsAsync(RoomSettings settings);
    Task SetMapProgressAsync(int percent);
    Task<bool> AbandonMatchAsync();
    Task<RoomInfo> ChangeBotAsync(int slot, SlotChange change);
    Task<Guid> StartGameAsync();
    Task<GameTicket> SpectateAsync(Guid matchId);
    Task<IReadOnlyList<MatchPlayerStatus>> GetMatchPlayersAsync(Guid matchId);
    Task<GameTicket> RejoinAsync();
    Task SendChatAsync(string channel, string text);

    /// <summary>Sends the zip of a report of a problem, with the session if there is one; the id the lobby gave it.</summary>
    Task<string> SendReportAsync(string zipPath, string note);
}

public sealed class LobbyApi : ILobbyApi
{
    private readonly AppSettings _settings;
    private HttpClient _http;
    private HubConnection? _hub;
    private string? _token;

    public LobbyApi(AppSettings settings)
    {
        _settings = settings;
        _http = CreateHttp(settings.ServerUrl);
    }

    public event Action<IReadOnlyList<RoomInfo>>? RoomsChanged;
    public event Action<RoomInfo>? RoomChanged;
    public event Action<Guid>? RoomClosed;
    public event Action<ChatMessage>? Chat;
    public event Action<IReadOnlyList<string>>? PresenceChanged;
    public event Action<IReadOnlyList<MatchInfo>>? MatchesChanged;
    public event Action<GameTicket>? GameStarting;
    public event Action<MatchInfo>? MatchChanged;
    public event Action<MatchResult>? MatchEnded;
    public event Action<ServerCapacity>? ServersChanged;
    public event Action<bool>? ConnectionChanged;

    private static HttpClient CreateHttp(string server) => new() { BaseAddress = new Uri(server), Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>The server address can change on the login screen.</summary>
    private void EnsureServer()
    {
        if (_http.BaseAddress?.ToString().TrimEnd('/') != _settings.ServerUrl.TrimEnd('/'))
        {
            _http.Dispose();
            _http = CreateHttp(_settings.ServerUrl);
        }
    }

    public async Task<bool> IsServerOnlineAsync()
    {
        try
        {
            EnsureServer();
            using HttpResponseMessage response = await _http.GetAsync("/");
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<RegionInfo>> GetRegionsAsync()
    {
        EnsureServer();
        return await Http(() => _http.GetFromJsonAsync<List<RegionInfo>>(LobbyRoutes.Regions)) ?? new List<RegionInfo>();
    }

    public async Task<IReadOnlyList<MapInfo>> GetMapsAsync()
    {
        EnsureServer();
        return await Http(() => _http.GetFromJsonAsync<List<MapInfo>>(LobbyRoutes.Maps)) ?? new List<MapInfo>();
    }

    public async Task DownloadMapFileAsync(string mapId, string fileName, Stream destination, IProgress<long>? progress)
    {
        EnsureServer();
        // A map takes longer than other calls, and the lobby sends it gzipped.
        using var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            BaseAddress = _http.BaseAddress,
            Timeout = TimeSpan.FromMinutes(10),
        };
        using HttpResponseMessage response = await Http(() => http.GetAsync(LobbyRoutes.MapFileUrl(mapId, fileName), HttpCompletionOption.ResponseHeadersRead));
        if (!response.IsSuccessStatusCode)
            throw new LobbyApiException("map_missing", Loc.T("Error.MapMissing"));
        await using Stream source = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[81920];
        long copied = 0;
        int read;
        while ((read = await Http(() => source.ReadAsync(buffer).AsTask())) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read));
            copied += read;
            progress?.Report(copied);
        }
    }

    public Task<AuthResponse> LoginAsync(string login, string password, bool remember) =>
        PostAuthAsync(LobbyRoutes.Login, new LoginRequest(login, password, remember));

    public Task<AuthResponse> RegisterAsync(string login, string password) =>
        PostAuthAsync(LobbyRoutes.Register, new RegisterRequest(login, password));

    private async Task<AuthResponse> PostAuthAsync(string route, object body)
    {
        EnsureServer();
        HttpResponseMessage response = await Http(() => _http.PostAsJsonAsync(route, body));
        if (!response.IsSuccessStatusCode)
            throw await ErrorOfAsync(response);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    /// <summary>The error of an answer of the lobby, by its code when it sent one.</summary>
    private static async Task<LobbyApiException> ErrorOfAsync(HttpResponseMessage response)
    {
        ErrorResponse? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException)
        {
        }
        return error is null
            ? new LobbyApiException("http", Loc.F("Error.Http", (int)response.StatusCode))
            : LobbyApiException.FromCode(error.Code, error.Message);
    }

    public async Task<string> SendReportAsync(string zipPath, string note)
    {
        EnsureServer();
        // Up to 16 MB, longer than the other calls on a slow line.
        using var http = new HttpClient { BaseAddress = _http.BaseAddress, Timeout = TimeSpan.FromMinutes(5) };
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(note), ReportUpload.NoteField);
        await using FileStream zip = File.OpenRead(zipPath);
        var file = new StreamContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        content.Add(file, ReportUpload.FileField, "report.zip");
        using var request = new HttpRequestMessage(HttpMethod.Post, LobbyRoutes.Reports) { Content = content };
        // The session of the sign-in, or the saved one when the lobby is not open, as in the window after a crash. The
        // lobby takes a report without one too.
        if ((_token ?? _settings.SessionToken) is { Length: > 0 } token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(ReportUpload.VersionHeader, ClientLog.Version);
        using HttpResponseMessage response = await Http(() => http.SendAsync(request));
        if (!response.IsSuccessStatusCode)
            throw await ErrorOfAsync(response);
        return (await response.Content.ReadFromJsonAsync<ReportResponse>())?.Id ?? "";
    }

    private static async Task<T> Http<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw LobbyApiException.FromCode("offline", exception.Message);
        }
    }

    public async Task ConnectAsync(string token)
    {
        EnsureServer();
        if (_hub is HubConnection old)
        {
            // Its end is not a lost connection: the events of a hub count only while it is the current one.
            _hub = null;
            await old.DisposeAsync();
        }
        _token = token;
        HubConnection hub = new HubConnectionBuilder()
            .WithUrl(new Uri(_http.BaseAddress!, LobbyRoutes.Hub), options => options.AccessTokenProvider = () => Task.FromResult<string?>(_token))
            .WithAutomaticReconnect()
            .Build();

        // The hub calls back on its own threads; the view models live on the UI thread.
        void On<T>(string method, Func<Action<T>?> handler) => hub.On<T>(method, value => Dispatcher.UIThread.Post(() => handler()?.Invoke(value)));
        On<IReadOnlyList<RoomInfo>>(nameof(ILobbyClient.RoomsChanged), () => RoomsChanged);
        On<RoomInfo>(nameof(ILobbyClient.RoomChanged), () => RoomChanged);
        On<Guid>(nameof(ILobbyClient.RoomClosed), () => RoomClosed);
        On<ChatMessage>(nameof(ILobbyClient.Chat), () => Chat);
        On<IReadOnlyList<string>>(nameof(ILobbyClient.PresenceChanged), () => PresenceChanged);
        On<IReadOnlyList<MatchInfo>>(nameof(ILobbyClient.MatchesChanged), () => MatchesChanged);
        On<GameTicket>(nameof(ILobbyClient.GameStarting), () => GameStarting);
        On<MatchInfo>(nameof(ILobbyClient.MatchChanged), () => MatchChanged);
        On<MatchResult>(nameof(ILobbyClient.MatchEnded), () => MatchEnded);
        On<ServerCapacity>(nameof(ILobbyClient.ServersChanged), () => ServersChanged);
        Task Connection(bool connected)
        {
            if (ReferenceEquals(_hub, hub))
                Dispatcher.UIThread.Post(() => ConnectionChanged?.Invoke(connected));
            return Task.CompletedTask;
        }
        hub.Reconnecting += _ => Connection(false);
        hub.Reconnected += _ => Connection(true);
        hub.Closed += _ => Connection(false);

        try
        {
            await hub.StartAsync();
        }
        catch (HttpRequestException exception)
        {
            await hub.DisposeAsync();
            throw exception.StatusCode == System.Net.HttpStatusCode.Unauthorized
                ? new LobbyApiException("session", Loc.T("Error.Session"))
                : LobbyApiException.FromCode("offline", exception.Message);
        }
        _hub = hub;
        Dispatcher.UIThread.Post(() => ConnectionChanged?.Invoke(true));
    }

    public async Task LogoutAsync()
    {
        if (_token is not null)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, LobbyRoutes.Logout);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                await _http.SendAsync(request);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
            }
        }
        if (_hub is not null)
            await _hub.DisposeAsync();
        _hub = null;
        _token = null;
    }

    private async Task<T> Invoke<T>(string method, params object?[] arguments)
    {
        HubConnection hub = _hub ?? throw LobbyApiException.FromCode("offline", "Not connected.");
        try
        {
            return await hub.InvokeCoreAsync<T>(method, arguments);
        }
        catch (HubException exception)
        {
            // The hub sends "code: message".
            string text = exception.Message.Split("HubException: ").Last();
            int colon = text.IndexOf(':');
            throw colon > 0 ? LobbyApiException.FromCode(text[..colon], text[(colon + 1)..].Trim()) : new LobbyApiException("hub", text);
        }
        catch (InvalidOperationException exception)
        {
            throw LobbyApiException.FromCode("offline", exception.Message);
        }
    }

    public Task<LobbyState> GetStateAsync() => Invoke<LobbyState>(LobbyMethods.GetState);
    public Task<RoomInfo> CreateRoomAsync(CreateRoomRequest request) => Invoke<RoomInfo>(LobbyMethods.CreateRoom, request);
    public Task<RoomInfo> JoinRoomAsync(Guid roomId, string? password) => Invoke<RoomInfo>(LobbyMethods.JoinRoom, roomId, password);
    public Task LeaveRoomAsync() => Invoke<bool>(LobbyMethods.LeaveRoom);
    public Task<RoomInfo> ChangeSlotAsync(SlotChange change) => Invoke<RoomInfo>(LobbyMethods.ChangeSlot, change);
    public Task<RoomInfo> SetReadyAsync(bool ready) => Invoke<RoomInfo>(LobbyMethods.SetReady, ready);
    public Task<RoomInfo> SetBotAsync(int slot, BotDifficulty? difficulty) => Invoke<RoomInfo>(LobbyMethods.SetBot, slot, difficulty);
    public Task<RoomInfo> SetMapAsync(string mapId) => Invoke<RoomInfo>(LobbyMethods.SetMap, mapId);
    public Task<RoomInfo> SetSettingsAsync(RoomSettings settings) => Invoke<RoomInfo>(LobbyMethods.SetSettings, settings);
    public Task SetMapProgressAsync(int percent) => Invoke<int>(LobbyMethods.SetMapProgress, percent);
    public Task<bool> AbandonMatchAsync() => Invoke<bool>(LobbyMethods.AbandonMatch);
    public Task<RoomInfo> ChangeBotAsync(int slot, SlotChange change) => Invoke<RoomInfo>(LobbyMethods.ChangeBot, slot, change);
    public Task<Guid> StartGameAsync() => Invoke<Guid>(LobbyMethods.StartGame);
    public Task<GameTicket> SpectateAsync(Guid matchId) => Invoke<GameTicket>(LobbyMethods.Spectate, matchId);
    public Task<IReadOnlyList<MatchPlayerStatus>> GetMatchPlayersAsync(Guid matchId) => Invoke<IReadOnlyList<MatchPlayerStatus>>(LobbyMethods.GetMatchPlayers, matchId);
    public Task<GameTicket> RejoinAsync() => Invoke<GameTicket>(LobbyMethods.Rejoin);
    public Task SendChatAsync(string channel, string text) => Invoke<bool>(LobbyMethods.SendChat, channel, text);
}
