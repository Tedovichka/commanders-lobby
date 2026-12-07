using System.Security.Cryptography;
using Lobby.Contracts;

namespace Lobby.Client.Services;

/// <summary>
/// Custom maps are not part of the game. Their files come from the lobby into the Maps folder of
/// the game, where the game finds them by the path in the game options.
/// </summary>
public sealed class MapInstaller
{
    private readonly GameLauncher _launcher;
    private readonly ILobbyApi _api;
    private readonly Dictionary<string, Task> _downloads = new();

    public MapInstaller(GameLauncher launcher, ILobbyApi api)
    {
        _launcher = launcher;
        _api = api;
    }

    /// <summary>Raised on the UI thread with the share of the map's bytes that are here, from 0 to 1.</summary>
    public event Action<string, double>? Progress;

    /// <summary>The folder of the map under Maps of the game; null without a game folder, or for a folder name that is a
    /// path. The names of the folder and the files come from the lobby, and lead nowhere out of Maps.</summary>
    private string? FolderOf(MapInfo map) =>
        _launcher.FindGameDirectory() is string game ? MapFolders.Inside(Path.Combine(game, "Maps"), map.Folder) : null;

    /// <summary>Whether every file of the map is in the game folder as the lobby has it.</summary>
    public bool IsInstalled(MapInfo map)
    {
        if (!map.IsCustom)
            return true;
        string? folder = FolderOf(map);
        return folder is not null && map.Files!.All(file => MapFolders.Inside(folder, file.Name) is string path && Matches(path, file));
    }

    /// <summary>Downloads the files that are missing or differ. Callers of the same map share one download.</summary>
    public Task EnsureAsync(MapInfo map)
    {
        if (!map.IsCustom)
            return Task.CompletedTask;
        if (_downloads.TryGetValue(map.Id, out Task? running) && !running.IsCompleted)
            return running;
        Task download = DownloadAsync(map);
        _downloads[map.Id] = download;
        return download;
    }

    private async Task DownloadAsync(MapInfo map)
    {
        string game = _launcher.FindGameDirectory() ?? throw new LobbyApiException("no_game_folder", Loc.T("Error.NoMapFolder"));
        string folder = MapFolders.Inside(Path.Combine(game, "Maps"), map.Folder) ?? throw OddName();
        try
        {
            await DownloadFilesAsync(map, folder);
            ClientLog.Write($"Downloaded the map {map.Id} into {folder}");
        }
        // A folder the player may not write, a full disk, a connection that broke off: the player hears of it,
        // and may try again, rather than wait for a map that does not come.
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ClientLog.Write($"Could not put the map {map.Id} into {folder}: {exception.GetType().Name}: {exception.Message}");
            throw new LobbyApiException("map_write", Loc.F("Error.MapWrite", folder, exception.Message));
        }
        catch (LobbyApiException exception)
        {
            ClientLog.Write($"Could not download the map {map.Id}: {exception.Code}: {exception.Message}");
            throw;
        }
    }

    private async Task DownloadFilesAsync(MapInfo map, string folder)
    {
        // Every name is checked before anything is written.
        List<(MapFileInfo File, string Target)> files = map.Files!.Select(file => (file, MapFolders.Inside(folder, file.Name) ?? throw OddName())).ToList();
        Directory.CreateDirectory(folder);
        long total = Math.Max(1, map.Files!.Sum(f => f.Size));
        long done = 0;
        foreach ((MapFileInfo file, string target) in files)
        {
            if (!Matches(target, file))
            {
                // A broken download never replaces a good file.
                string partial = target + ".download";
                long before = done;
                await using (FileStream stream = File.Create(partial))
                    await _api.DownloadMapFileAsync(map.Id, file.Name, stream, new Progress<long>(bytes => Progress?.Invoke(map.Id, (before + bytes) / (double)total)));
                if (!Matches(partial, file))
                {
                    File.Delete(partial);
                    throw new LobbyApiException("map_corrupt", Loc.T("Error.MapCorrupt"));
                }
                File.Move(partial, target, overwrite: true);
            }
            done += file.Size;
            Progress?.Invoke(map.Id, done / (double)total);
        }
    }

    private static LobbyApiException OddName() => new("map_name", Loc.T("Error.MapName"));

    private static bool Matches(string path, MapFileInfo file)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != file.Size)
            return false;
        using FileStream stream = File.OpenRead(path);
        return string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), file.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
