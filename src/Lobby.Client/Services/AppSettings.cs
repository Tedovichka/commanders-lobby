using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lobby.Client.Services;

/// <summary>What the client remembers between starts, in the user's application data folder.</summary>
public sealed class AppSettings
{
    /// <summary>The server of Commanders Online, behind Cloudflare: the games go through it too, see GameTunnel.</summary>
    public const string DefaultServerUrl = "https://play.commanders-online.net";

    /// <summary>
    /// The server, which players do not choose: COMMANDERS_SERVER names another one for tests. It is not kept
    /// in the settings, so that the address an older client kept gives way to this one.
    /// </summary>
    [JsonIgnore]
    public string ServerUrl { get; set; } = Variable("COMMANDERS_SERVER", "LOBBY_URL") is { Length: > 0 } url ? url : DefaultServerUrl;

    /// <summary>The Zero Hour folder with CommandersOnlineGame.exe. Null: search the Steam libraries.</summary>
    public string? GameDirectory { get; set; }

    public string? Login { get; set; }

    /// <summary>Kept only with "remember me". The password is never stored.</summary>
    public string? SessionToken { get; set; }

    public bool Remember { get; set; } = true;

    /// <summary>A region the player chose by hand. Null: the region with the lowest ping.</summary>
    public string? Region { get; set; }

    /// <summary>The language of the client: "en".</summary>
    public string Language { get; set; } = "en";

    /// <summary>The size of the game window, or of the screen in full screen, like "1600x900".</summary>
    public string Resolution { get; set; } = "1600x900";

    public bool FullScreen { get; set; }

    /// <summary>How high the camera may go in a game, in percent of the original game.</summary>
    public int CameraHeight { get; set; } = 100;

    /// <summary>Units move smoothly between the frames of the server, and its snapshots play evenly, a frame or two later.</summary>
    public bool SmoothMotion { get; set; } = true;

    /// <summary>The frame limit of the game in a match, 0 for none.</summary>
    public int MatchFps { get; set; }

    /// <summary>On Linux without Zero Hour from Steam, what runs the game: "proton" or "wine", see LinuxRunner.</summary>
    public string? LinuxRunner { get; set; }

    /// <summary>
    /// Each profile keeps its own settings and session, so two clients on one computer are two players.
    /// The profile comes from --profile or COMMANDERS_PROFILE; without one the client uses the main folder.
    /// </summary>
    public static string Profile { get; set; } = Variable("COMMANDERS_PROFILE", "LOBBY_PROFILE") ?? "";

    /// <summary>The folder of the client in the user's application data: %APPDATA% on Windows, ~/.config on Linux.</summary>
    public static string MainFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CommandersOnline");

    public static string Folder => string.IsNullOrWhiteSpace(Profile)
        ? MainFolder
        : Path.Combine(MainFolder, "profiles", SafeName(Profile));

    /// <summary>
    /// The client was the lobby client before, with its folder named LobbyClient: the settings, the session
    /// and the profiles move to the new folder, once, so that a player stays signed in.
    /// </summary>
    public static void MoveOldFolder()
    {
        string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LobbyClient");
        try
        {
            if (Directory.Exists(old) && !Directory.Exists(MainFolder))
                Directory.Move(old, MainFolder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>An environment variable by its name, or by the name it had before.</summary>
    private static string? Variable(string name, string oldName) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : Environment.GetEnvironmentVariable(oldName);

    private static string SafeName(string profile) =>
        new string(profile.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());

    private static string FilePath => Path.Combine(Folder, "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
