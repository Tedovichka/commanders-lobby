using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Lobby.Client.Services;

/// <summary>A file by its path below a folder, for the log and the report.</summary>
public sealed record FolderFile(string Path, long Size, DateTime Time)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Path} ({Size:N0} bytes)");
}

/// <summary>
/// What in the Zero Hour folder matters when the game breaks: the build of the kit; the archives that are not of Zero Hour,
/// which the game loads too, every .big below its folder, as the ControlBarPro of GenPatcher; the loose INI files of
/// Data\INI, which override every archive; the DLLs that the game takes before those of the system, as the d3d8.dll of
/// GenTool. And the folder where the game keeps its options, its logs and its crashes.
/// </summary>
public static class GameFolder
{
    public const string VersionFile = "CommandersOnline-version.txt";
    public const string CrashInfo = "ReleaseCrashInfo.txt";
    public const string CrashInfoBefore = "ReleaseCrashInfoPrev.txt";

    /// <summary>The DLLs that a mod or a tool puts next to a game to be loaded instead of those of the system.</summary>
    public static readonly string[] ProxyDlls = { "d3d8.dll", "d3d9.dll", "dxgi.dll", "dinput8.dll", "ddraw.dll", "dsound.dll", "version.dll", "winmm.dll" };

    // The archives of Zero Hour in its folder, where <L> is the language of the game, and the INI archive in Data\INI.
    private static readonly HashSet<string> Originals = OriginalArchives();

    private static HashSet<string> OriginalArchives()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine("Data", "INI", "INIZH.big") };
        foreach (string archive in new[] { "AudioZH", "Audio<L>ZH", "<L>ZH", "GensecZH", "INIZH", "MapsZH", "Music", "MusicZH", "PatchZH",
                     "ShadersZH", "Speech<L>ZH", "SpeechZH", "TerrainZH", "TexturesZH", "W3D<L>ZH", "W3DZH", "WindowZH" })
        {
            foreach (string language in CommunityPatch.Languages)
                names.Add(archive.Replace("<L>", language, StringComparison.Ordinal) + ".big");
        }
        return names;
    }

    private static readonly EnumerationOptions Below = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        AttributesToSkip = 0,
        MaxRecursionDepth = 12,
    };

    private static readonly EnumerationOptions Here = new() { IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };

    /// <summary>The first line of CommandersOnline-version.txt of the kit, which names the build.</summary>
    public static string Version(string gameDirectory)
    {
        try
        {
            return File.ReadLines(Path.Combine(gameDirectory, VersionFile)).FirstOrDefault()?.Trim() ?? "";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>The files of a pattern below a folder, by their paths there; none when it is not there.</summary>
    public static IReadOnlyList<FolderFile> Files(string folder, string pattern, bool below = true)
    {
        if (!Directory.Exists(folder))
            return Array.Empty<FolderFile>();
        return new DirectoryInfo(folder).EnumerateFiles(pattern, below ? Below : Here)
            .Select(f => new FolderFile(Path.GetRelativePath(folder, f.FullName), f.Length, f.LastWriteTimeUtc))
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The newest files of a pattern in a folder, the newest first.</summary>
    public static IReadOnlyList<FileInfo> Newest(string folder, string pattern, int count) =>
        Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles(pattern, Here).OrderByDescending(f => f.LastWriteTimeUtc).Take(count).ToList()
            : Array.Empty<FileInfo>();

    public static bool IsOriginal(string archive) => Originals.Contains(archive);

    /// <summary>Every .big below the game folder, which the game loads all.</summary>
    public static IReadOnlyList<FolderFile> Archives(string gameDirectory) => Files(gameDirectory, "*.big");

    public static IReadOnlyList<FolderFile> ForeignArchives(string gameDirectory) => Archives(gameDirectory).Where(a => !IsOriginal(a.Path)).ToList();

    public static IReadOnlyList<FolderFile> LooseIni(string gameDirectory) =>
        Files(Path.Combine(gameDirectory, "Data", "INI"), "*.ini").Select(f => f with { Path = Path.Combine("Data", "INI", f.Path) }).ToList();

    public static IReadOnlyList<FolderFile> Proxies(string gameDirectory) =>
        Files(gameDirectory, "*.dll", below: false).Where(f => ProxyDlls.Contains(f.Path, StringComparer.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// The folders where the game may keep its options, logs and crashes: CommandersOnlineData in the Zero Hour folder, or on
    /// Windows %LOCALAPPDATA%\CommandersOnline\GameData when that folder is read only, as under Program Files.
    /// </summary>
    public static IEnumerable<string> DataFolders(string gameDirectory)
    {
        yield return Path.Combine(gameDirectory, "CommandersOnlineData");
        if (OperatingSystem.IsWindows())
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CommandersOnline", "GameData");
    }

    /// <summary>The one the game uses: of those there are, the one it wrote to last.</summary>
    public static string? DataFolder(string gameDirectory) => DataFolders(gameDirectory).Where(Directory.Exists).MaxBy(LastUse);

    private static DateTime LastUse(string folder)
    {
        DateTime last = DateTime.MinValue;
        foreach (string name in new[] { "Options.ini", CrashInfo })
        {
            var file = new FileInfo(Path.Combine(folder, name));
            if (file.Exists && file.LastWriteTimeUtc > last)
                last = file.LastWriteTimeUtc;
        }
        foreach (FileInfo log in Newest(Path.Combine(folder, "Logs"), "game-*.log", 1))
            last = log.LastWriteTimeUtc > last ? log.LastWriteTimeUtc : last;
        return last;
    }

    /// <summary>The files for the log: none, or each with its size.</summary>
    public static string Describe(IReadOnlyList<FolderFile> files) => files.Count == 0 ? "none" : string.Join(", ", files);

    /// <summary>The first lines of a text file that another program may still write.</summary>
    public static IReadOnlyList<string> FirstLines(string path, int count)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = new List<string>();
        while (lines.Count < count && reader.ReadLine() is string line)
            lines.Add(line);
        return lines;
    }

    /// <summary>The last lines of a text file, out of its last 64 KB.</summary>
    public static IReadOnlyList<string> LastLines(string path, int count)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long start = Math.Max(0, stream.Length - 65536);
        stream.Seek(start, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        List<string> lines = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (start > 0)
            lines.RemoveAt(0); // the end of a line that began before
        if (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines.TakeLast(count).ToList();
    }
}

/// <summary>
/// A start of the game, in the client log: the program and its arguments, the folders, the build, the Community Patch
/// and what in the Zero Hour folder could break the game. When it ends: its code and how long it ran, and after a crash
/// the start of the crash report of the game and the end of its log.
/// </summary>
public sealed class GameRun
{
    private readonly string _gameDirectory;
    private readonly DateTime _started = DateTime.UtcNow;
    // The crash reports there were before the start, by their times, to tell a new one.
    private readonly Dictionary<string, DateTime?> _crashes = new();

    private GameRun(string gameDirectory)
    {
        _gameDirectory = gameDirectory;
        foreach (string folder in GameFolder.DataFolders(gameDirectory))
        {
            var info = new FileInfo(Path.Combine(folder, GameFolder.CrashInfo));
            _crashes[info.FullName] = info.Exists ? info.LastWriteTimeUtc : null;
        }
    }

    public Process Process { get; private set; } = null!;

    /// <summary>Writes how the game starts into the client log, and starts it.</summary>
    /// <exception cref="Win32Exception">The program cannot start.</exception>
    /// <exception cref="InvalidOperationException">The program cannot start.</exception>
    public static GameRun Start(ProcessStartInfo start, string gameDirectory, string? patch)
    {
        var run = new GameRun(gameDirectory);
        run.LogStart(start, patch);
        try
        {
            run.Process = Process.Start(start) ?? throw new InvalidOperationException("no process");
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            ClientLog.Write("The game did not start: " + exception.Message);
            throw;
        }
        ClientLog.Write("The game runs as process " + run.Process.Id.ToString(CultureInfo.InvariantCulture));
        return run;
    }

    private void LogStart(ProcessStartInfo start, string? patch)
    {
        var command = new StringBuilder("Starting the game: ").Append(Quote(start.FileName));
        foreach (string argument in start.ArgumentList)
            command.Append(' ').Append(Quote(argument));
        command.Append(", in ").Append(start.WorkingDirectory);
        // What run-game-client.sh takes from the client on Linux.
        foreach (string name in new[] { "CLIENT_ARGS", "GAME_MOD", "COMMANDERS_RUNNER" })
        {
            if (start.Environment.TryGetValue(name, out string? value) && !string.IsNullOrEmpty(value))
                command.Append(", ").Append(name).Append('=').Append(value);
        }
        ClientLog.Write(command.ToString());
        string version = GameFolder.Version(_gameDirectory);
        ClientLog.Write($"The game folder {_gameDirectory}, build {(version.Length > 0 ? version : "unknown")}, the Community Patch {patch ?? "none"}");
        try
        {
            ClientLog.Write("Archives that are not of Zero Hour, which the game loads too: " + GameFolder.Describe(GameFolder.ForeignArchives(_gameDirectory)));
            ClientLog.Write("Loose INI files, which override the archives: " + GameFolder.Describe(GameFolder.LooseIni(_gameDirectory)));
            ClientLog.Write("DLLs that the game takes before those of the system: " + GameFolder.Describe(GameFolder.Proxies(_gameDirectory)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ClientLog.Write("Could not look through the game folder: " + exception.Message);
        }
    }

    private static string Quote(string argument) => argument.Length > 0 && !argument.Contains(' ') && !argument.Contains('"') ? argument : $"\"{argument}\"";

    /// <summary>
    /// Writes how the game ended. True when it crashed: it wrote a new crash report, or it ended with another code than 0
    /// while the client did not stop it.
    /// </summary>
    public bool Ended(bool stopped = false)
    {
        int? code = Process.HasExited ? Process.ExitCode : null;
        TimeSpan time = DateTime.UtcNow - _started;
        string? crash = _crashes.Where(c => File.Exists(c.Key) && File.GetLastWriteTimeUtc(c.Key) != c.Value).Select(c => c.Key).FirstOrDefault();
        bool crashed = crash is not null || (!stopped && code is not null and not 0);
        ClientLog.Write(string.Create(CultureInfo.InvariantCulture,
            $"The game ended after {(int)time.TotalHours}:{time:mm\\:ss} with code {(code is int c ? $"0x{(uint)c:X8}" : "unknown")}{(stopped ? ", stopped by the client" : "")}{(crashed ? ": a crash" : "")}"));
        try
        {
            if (crash is not null)
                ClientLog.Write($"The crash report of the game, {crash}:" + Indent(GameFolder.FirstLines(crash, 6)));
            if (crashed && GameFolder.DataFolder(_gameDirectory) is string data
                && GameFolder.Newest(Path.Combine(data, "Logs"), "game-*.log", 1).FirstOrDefault() is FileInfo log && log.LastWriteTimeUtc >= _started.AddSeconds(-5))
                ClientLog.Write($"The end of the log of the game, {log.FullName}:" + Indent(GameFolder.LastLines(log.FullName, 40)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ClientLog.Write("Could not read what the game wrote of the crash: " + exception.Message);
        }
        return crashed;
    }

    private static string Indent(IEnumerable<string> lines) => string.Concat(lines.Select(line => Environment.NewLine + "    " + line));
}
