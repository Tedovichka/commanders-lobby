using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Lobby.Server;

/// <summary>
/// The processes of the game servers beyond the life of the service that started them: a note of each in a file, its number
/// and when it started, so that the next run of the service finds it again and can end it. The number alone may belong to
/// another process by then. By /proc: on other systems than Linux nothing is noted and nothing found.
/// </summary>
public static class ServerProcesses
{
    /// <summary>The note of the game server of a game, in the folder of the game.</summary>
    public const string NoteFile = "server.pid";

    /// <summary>The score of a process that the kernel ends first when the memory runs out.</summary>
    private const int MostToGo = 1000;

    public static void Note(string path, int pid)
    {
        if (StatOf(pid) is not { } stat)
            return;
        try
        {
            File.WriteAllText(path, FormattableString.Invariant($"{pid} {stat.Started}\n"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Without a note the next run of the service does not find it, as before the notes.
        }
    }

    /// <summary>The process of a note that still runs, 0 for none.</summary>
    public static int Noted(string path)
    {
        try
        {
            string[] words = File.Exists(path) ? File.ReadAllText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [];
            return words.Length == 2 && int.TryParse(words[0], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) && pid > 1
                && StatOf(pid)?.Started == words[1] ? pid : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>The game server of the note in the folder of a game, while it runs; null for none.</summary>
    public static IGameServerProcess? OfGame(string directory) =>
        Noted(Path.Combine(directory, NoteFile)) is int pid and > 0 ? new Found(pid) : null;

    /// <summary>The kernel ends this process, and those under it, before the others when the memory runs out.</summary>
    public static void EndsFirst(int root) => TreeEndsWith(root, MostToGo);

    /// <summary>
    /// The kernel ends this process, and those under it, before this service and its games when the memory runs out, but
    /// after those of EndsFirst: a host of game servers, without which the games run on.
    /// </summary>
    public static void EndsBeforeThisOne(int root)
    {
        if (ScoreOf("self") is int own)
            TreeEndsWith(root, (own + MostToGo) / 2);
    }

    /// <summary>The kernel ends this process no sooner than this service when the memory runs out: a game that a host started.</summary>
    public static void EndsAsThisOne(int pid)
    {
        if (ScoreOf("self") is int own)
            EndsWith(pid, own);
    }

    private static int? ScoreOf(string process)
    {
        try
        {
            return OperatingSystem.IsLinux() && int.TryParse(File.ReadAllText($"/proc/{process}/oom_score_adj"), NumberStyles.AllowLeadingSign
                | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out int score) ? score : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The root first: what it starts from then on has its score, and what it started before is found under it.</summary>
    private static void TreeEndsWith(int root, int score)
    {
        EndsWith(root, score);
        foreach (int pid in Tree(root, new HashSet<int>()).Skip(1))
            EndsWith(pid, score);
    }

    private static void EndsWith(int pid, int score)
    {
        if (!OperatingSystem.IsLinux() || pid <= 1)
            return;
        try
        {
            File.WriteAllText(FormattableString.Invariant($"/proc/{pid}/oom_score_adj"), score.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Ends a process and those under it, but the ones of <paramref name="spared"/> and what is under them.</summary>
    /// <returns>How many it ended.</returns>
    public static int EndTree(int root, IReadOnlySet<int> spared)
    {
        if (spared.Contains(root))
            return 0;
        int ended = 0;
        foreach (int pid in Tree(root, spared))
        {
            try
            {
                using Process process = Process.GetProcessById(pid);
                process.Kill();
                ++ended;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // It went already.
            }
        }
        return ended;
    }

    /// <summary>A process and those under it, but the ones of <paramref name="spared"/> and what is under them.</summary>
    private static List<int> Tree(int root, IReadOnlySet<int> spared)
    {
        ILookup<int, int> children = Children();
        var tree = new List<int> { root };
        for (int i = 0; i < tree.Count; ++i)
            tree.AddRange(children[tree[i]].Where(pid => !spared.Contains(pid) && !tree.Contains(pid)));
        return tree;
    }

    private static ILookup<int, int> Children()
    {
        var pairs = new List<(int Parent, int Pid)>();
        if (OperatingSystem.IsLinux())
        {
            foreach (string folder in Directory.EnumerateDirectories("/proc"))
            {
                if (int.TryParse(Path.GetFileName(folder), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) && StatOf(pid) is { } stat)
                    pairs.Add((stat.Parent, pid));
            }
        }
        return pairs.ToLookup(p => p.Parent, p => p.Pid);
    }

    /// <summary>The parent of a process and its start in ticks since the start of the system; null when it does not run.</summary>
    private static (int Parent, string Started)? StatOf(int pid)
    {
        if (!OperatingSystem.IsLinux())
            return null;
        try
        {
            string stat = File.ReadAllText(FormattableString.Invariant($"/proc/{pid}/stat"));
            // The name, in brackets, may hold spaces and brackets itself: state, parent and the rest come after the last one.
            string[] words = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length > 19 && words[0] is not ("Z" or "X") ? (int.Parse(words[1], CultureInfo.InvariantCulture), words[19]) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    /// <summary>A game server that an earlier run of the service started.</summary>
    private sealed class Found(int pid) : IGameServerProcess
    {
        private readonly string? _started = StatOf(pid)?.Started;

        public int ProcessId => pid;

        public bool HasExited => _started is null || StatOf(pid)?.Started != _started;

        public void Kill()
        {
            if (!HasExited)
                EndTree(pid, new HashSet<int>());
        }
    }
}
