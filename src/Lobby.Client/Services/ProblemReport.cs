using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Lobby.Contracts;

namespace Lobby.Client.Services;

/// <summary>
/// A report of a problem for those who run the server, with one button: the logs of the client and of the game, the last
/// crash of the game with its small dump, its options, and listing.txt of the system and of the Zero Hour folder, in a zip
/// of 16 MB at most that goes to the lobby (ReportUpload). Never the full dumps of the game, of hundreds of MB, and
/// nothing of the session or the settings file.
/// </summary>
public static class ProblemReport
{
    // A longer log goes in with its end.
    private const long LogBytes = 4 * 1024 * 1024;

    /// <summary>Makes the report and sends it; the id the lobby gave it.</summary>
    /// <exception cref="LobbyApiException">It could not be made or sent.</exception>
    public static async Task<string> SendAsync(ILobbyApi api, AppSettings settings, string? gameDirectory, string note)
    {
        note = note.Trim();
        note = note[..Math.Min(note.Length, ReportUpload.MaxNoteLength)];
        ClientLog.Write("Sending a report");
        string zip;
        try
        {
            zip = await Task.Run(() => Build(settings, gameDirectory, note));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ClientLog.Write("Could not make the report: " + exception.Message);
            throw new LobbyApiException("report_failed", exception.Message);
        }
        try
        {
            string id = await api.SendReportAsync(zip, note);
            ClientLog.Write("Sent the report " + id);
            return id;
        }
        catch (LobbyApiException exception)
        {
            ClientLog.Write("The report was not sent: " + exception.Message);
            throw;
        }
        finally
        {
            try
            {
                File.Delete(zip);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>A file of the report. One that need not be kept goes when the zip is too large: the dump first, then the oldest logs.</summary>
    private sealed record Part(string Name, string Path, long Size, DateTime Time, bool Keep, bool Dump = false);

    /// <summary>The zip in the folder for temporary files.</summary>
    public static string Build(AppSettings settings, string? gameDirectory, string note)
    {
        var parts = new List<Part>();
        void Add(string name, string path, bool keep, bool dump = false)
        {
            var file = new FileInfo(path);
            if (file.Exists)
                parts.Add(new Part(name, path, dump ? file.Length : Math.Min(file.Length, LogBytes), file.LastWriteTimeUtc, keep, dump));
        }
        string client = AppSettings.Folder;
        Add("client/commanders-online.log", ClientLog.FilePath, keep: true);
        Add("client/commanders-online.prev.log", ClientLog.PreviousPath, keep: false);
        Add("client/game-window.log", Path.Combine(client, "game-window.log"), keep: false);
        Add("client/game-window.prev.log", Path.Combine(client, "game-window.prev.log"), keep: false);
        foreach (FileInfo log in GameFolder.Newest(Path.Combine(client, "tickets"), "*.log", 5))
            Add("client/tickets/" + log.Name, log.FullName, keep: false);
        string? data = gameDirectory is null ? null : GameFolder.DataFolder(gameDirectory);
        if (gameDirectory is not null)
            Add(GameFolder.VersionFile, Path.Combine(gameDirectory, GameFolder.VersionFile), keep: true);
        if (data is not null)
        {
            Add("game/Options.ini", Path.Combine(data, "Options.ini"), keep: true);
            Add("game/" + GameFolder.CrashInfo, Path.Combine(data, GameFolder.CrashInfo), keep: true);
            Add("game/" + GameFolder.CrashInfoBefore, Path.Combine(data, GameFolder.CrashInfoBefore), keep: true);
            IReadOnlyList<FileInfo> logs = GameFolder.Newest(Path.Combine(data, "Logs"), "game-*.log", 5);
            for (int i = 0; i < logs.Count; ++i)
                Add("game/Logs/" + logs[i].Name, logs[i].FullName, keep: i == 0);
            // The mini dump only: the full ones, CrashFZ, have hundreds of MB.
            foreach (FileInfo dump in GameFolder.Newest(Path.Combine(data, "CrashDumps"), "CrashMZ-*.dmp", 1))
                Add("game/CrashDumps/" + dump.Name, dump.FullName, keep: false, dump: true);
        }
        string listing = Listing(settings, gameDirectory, data, note);

        string zip = Path.Combine(Path.GetTempPath(), $"commanders-online-report-{Guid.NewGuid():N}.zip");
        var drop = new Queue<Part>(parts.Where(p => !p.Keep).OrderByDescending(p => p.Dump).ThenBy(p => p.Time));
        var left = new List<string>();
        while (true)
        {
            Write(zip, parts, listing, left);
            long excess = new FileInfo(zip).Length - ReportUpload.MaxBytes;
            if (excess <= 0 || drop.Count == 0)
                return zip;
            // A part takes no more than its size in the zip: the fewest go that could make it fit, and the zip is made again.
            for (long freed = 0; freed < excess && drop.Count > 0;)
            {
                Part part = drop.Dequeue();
                parts.Remove(part);
                left.Add(part.Name);
                freed += part.Size;
            }
        }
    }

    private static void Write(string zip, IReadOnlyList<Part> parts, string listing, IReadOnlyList<string> left)
    {
        var unread = new List<string>();
        using var file = new FileStream(zip, FileMode.Create, FileAccess.ReadWrite);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (Part part in parts)
        {
            try
            {
                using var source = new FileStream(part.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (!part.Dump && source.Length > LogBytes)
                    source.Seek(-LogBytes, SeekOrigin.End);
                ZipArchiveEntry entry = archive.CreateEntry(part.Name, CompressionLevel.Optimal);
                entry.LastWriteTime = part.Time.ToLocalTime();
                using Stream target = entry.Open();
                source.CopyTo(target);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                unread.Add($"{part.Name}: {exception.Message}");
            }
        }
        var text = new StringBuilder(listing);
        if (left.Count > 0)
            Section(text, "Left out, for the size of the report", left);
        if (unread.Count > 0)
            Section(text, "Could not be read", unread);
        using Stream listingEntry = archive.CreateEntry("listing.txt", CompressionLevel.Optimal).Open();
        listingEntry.Write(Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <summary>The system, the settings that start the game, and what the Zero Hour folder holds.</summary>
    private static string Listing(AppSettings settings, string? game, string? data, string note)
    {
        var text = new StringBuilder();
        void Line(string line) => text.Append(line).Append('\n');
        Line(string.Create(CultureInfo.InvariantCulture, $"Commanders Online report, {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}"));
        Line($"Client {ClientLog.Version}, {RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}");
        Line($"System {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {Environment.ProcessorCount} processors, "
             + $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024)} MB of memory");
        Line($"Game {settings.Resolution}{(settings.FullScreen ? " full screen" : " in a window")}, camera {settings.CameraHeight}%, "
             + $"smooth motion {(settings.SmoothMotion ? "on" : "off")}, frame limit {settings.MatchFps}");
        if (OperatingSystem.IsLinux())
            Line("Runner " + (settings.LinuxRunner ?? "Steam"));
        Line($"Client folder {AppSettings.Folder}" + (AppSettings.Profile.Length > 0 ? ", profile " + AppSettings.Profile : ""));
        Line("Game folder " + (game ?? "not found"));
        Line("Game data folder " + (data ?? "none"));
        if (note.Length > 0)
            Section(text, "What happened", new[] { note });
        if (game is null)
            return text.ToString();
        try
        {
            var top = new DirectoryInfo(game).EnumerateFileSystemInfos().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .Select(f => f is FileInfo file ? Row(new FolderFile(f.Name, file.Length, f.LastWriteTimeUtc)) : $"{"<folder>",14}  {f.LastWriteTimeUtc:yyyy-MM-dd HH:mm}  {f.Name}");
            Section(text, "The game folder", top);
            Section(text, "The .big archives below the game folder, which the game loads all; * not of Zero Hour",
                GameFolder.Archives(game).Select(a => Row(a) + (GameFolder.IsOriginal(a.Path) ? "" : "  *")));
            Section(text, "Data\\INI, whose loose files override the archives", GameFolder.Files(Path.Combine(game, "Data", "INI"), "*").Select(Row));
            Section(text, "DLLs that the game takes before those of the system", GameFolder.Proxies(game).Select(Row));
            Section(text, CommunityPatch.KitFolder, GameFolder.Files(Path.Combine(game, CommunityPatch.KitFolder), "*").Select(Row));
            string prepared = Path.Combine(AppSettings.MainFolder, "patch");
            Section(text, "The Community Patch prepared for the game, " + prepared, GameFolder.Files(prepared, "*").Select(Row));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Line("Could not look through the game folder: " + exception.Message);
        }
        return text.ToString();
    }

    private static string Row(FolderFile file) => string.Create(CultureInfo.InvariantCulture, $"{file.Size,14:N0}  {file.Time:yyyy-MM-dd HH:mm}  {file.Path}");

    private static void Section(StringBuilder text, string title, IEnumerable<string> lines)
    {
        text.Append('\n').Append("== ").Append(title).Append(" ==\n");
        int count = 0;
        foreach (string line in lines)
        {
            text.Append(line).Append('\n');
            ++count;
        }
        if (count == 0)
            text.Append("none\n");
    }
}
