using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace Lobby.Client.Services;

/// <summary>What there is on Linux to run the game with, as run-game-client.sh --runners finds it.</summary>
/// <param name="Steam">Zero Hour from Steam, with its Proton and prefix: nothing to choose.</param>
/// <param name="Proton">A Proton for umu-launcher: the GE-Proton the client downloaded, or one of Steam.</param>
/// <param name="Umu">umu-launcher of the system or the one the client downloaded, which runs with Python 3.10.</param>
/// <param name="Python">Python 3.10 or newer, for the umu-launcher the client downloads.</param>
/// <param name="Wine">The Wine of the system.</param>
public sealed record RunnerProbe(bool Steam, string? Proton, string? Umu, bool Python, string? Wine)
{
    /// <summary>Proton can run: umu-launcher is there, or the client can download one that runs.</summary>
    public bool ProtonPossible => Umu is not null || Python;
}

/// <summary>A download of the client with the sum it must have.</summary>
internal sealed record RunnerDownload(string Name, string Url, long Bytes, string Sha512);

/// <summary>One step of the setup of Proton or Wine, for the window that shows it.</summary>
/// <param name="Fraction">How far the step is, 0 to 1; null while the step cannot tell.</param>
public sealed record RunnerStep(string Text, double? Fraction);

/// <summary>
/// Zero Hour without the Proton of its Steam version, from a disc or the EA app, runs on Linux through
/// Proton in the Steam runtime with umu-launcher, or through the Wine of the system. The player chooses
/// once. For Proton the client downloads umu-launcher and GE-Proton when the system has neither, of the
/// versions below, and lets umu make the prefix, which downloads the Steam runtime the first time.
/// proton-env.sh finds what is there and starts the game with it.
/// </summary>
public static class LinuxRunner
{
    public const string Proton = "proton";
    public const string Wine = "wine";

    private static readonly RunnerDownload Umu = new("umu-launcher 1.4.4",
        "https://github.com/Open-Wine-Components/umu-launcher/releases/download/1.4.4/umu-launcher-1.4.4-zipapp.tar", 430_080,
        "aa1688bc17c590f92be101d2846dd28e2c5cf28d642116e03fba68709e32925080d0087c278195f9ed66ef8cbd1d71a9d214259461ec26f08f3319e0b046476c");

    private static readonly RunnerDownload GeProton = new("GE-Proton11-11",
        "https://github.com/GloriousEggroll/proton-ge-custom/releases/download/GE-Proton11-11/GE-Proton11-11-x86_64.tar.gz", 564_789_552,
        "45721a7b625b2404d8896bb5e2a8b87fc9623a394873a6dd6b900c839681d5c01ec694ca00d003fc9c733c5f6c5648af8171985656f9fa47e20999fbebdbe235");

    // The Steam runtime that umu downloads by itself, when it has none yet.
    private const long RuntimeBytes = 190_000_000;

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The folder of the downloads and the prefixes, as proton-env.sh names it.</summary>
    public static string DataFolder => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } data ? data : Path.Combine(Home, ".local", "share"),
        "CommandersOnline");

    private static string PrefixOf(string runner) => Path.Combine(DataFolder, runner == Proton ? "proton-prefix" : "wine-prefix");

    /// <summary>What there is, or null when the script cannot tell.</summary>
    public static RunnerProbe? Probe(string gameDirectory)
    {
        var start = new ProcessStartInfo("bash")
        {
            WorkingDirectory = gameDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(gameDirectory, GameLauncher.LinuxScript));
        start.ArgumentList.Add("--runners");
        var values = new Dictionary<string, string>();
        try
        {
            using Process probe = Process.Start(start) ?? throw new InvalidOperationException();
            string output = probe.StandardOutput.ReadToEnd();
            probe.WaitForExit();
            foreach (string line in output.Split('\n'))
            {
                int equals = line.IndexOf('=');
                if (equals > 0)
                    values[line[..equals]] = line[(equals + 1)..].Trim();
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            ClientLog.Write("Could not ask what runs the game: " + exception.Message);
            return null;
        }
        if (!values.ContainsKey("steam"))
            return null;
        string? Found(string key) => values.TryGetValue(key, out string? value) && value.Length > 0 ? value : null;
        return new RunnerProbe(values["steam"] == "1", Found("proton"), Found("umu"), values.GetValueOrDefault("python") == "1", Found("wine"));
    }

    /// <summary>The game starts without asking: from Steam, or with the choice of the player, which is set up.</summary>
    public static bool IsReady(RunnerProbe probe, string? choice) => probe.Steam || choice switch
    {
        Proton => probe.Proton is not null && probe.Umu is not null && HasPrefix(Proton),
        Wine => probe.Wine is not null && HasPrefix(Wine),
        _ => false,
    };

    private static bool HasPrefix(string runner) => Directory.Exists(Path.Combine(PrefixOf(runner), "drive_c"));

    /// <summary>How much Proton downloads, in bytes: GE-Proton without a Proton of Steam, the runtime once.</summary>
    public static long ProtonDownloadBytes(RunnerProbe probe) =>
        (probe.Umu is null ? Umu.Bytes : 0) + (probe.Proton is null ? GeProton.Bytes : 0)
        + (Directory.Exists(Path.Combine(Home, ".local", "share", "umu")) ? 0 : RuntimeBytes);

    public static string Megabytes(long bytes) => (bytes / 1_000_000.0).ToString("0", CultureInfo.InvariantCulture) + " MB";

    /// <summary>Downloads what Proton lacks, then makes the prefix of the choice through the script.</summary>
    public static async Task SetUpAsync(string gameDirectory, string choice, RunnerProbe probe, IProgress<RunnerStep> progress, CancellationToken token)
    {
        if (choice == Proton)
        {
            Directory.CreateDirectory(DataFolder);
            if (probe.Umu is null)
                await InstallAsync(Umu, "umu", Path.Combine(DataFolder, "umu"), progress, token);
            if (probe.Proton is null)
                await InstallAsync(GeProton, GeProton.Name, Path.Combine(DataFolder, "proton", GeProton.Name), progress, token);
        }
        await PrepareAsync(gameDirectory, choice, progress, token);
    }

    // Downloads an archive, checks its sum, unpacks it and puts its folder in place of an older one.
    private static async Task InstallAsync(RunnerDownload download, string folderInArchive, string target, IProgress<RunnerStep> progress, CancellationToken token)
    {
        string archive = Path.Combine(DataFolder, Path.GetFileName(new Uri(download.Url).AbsolutePath) + ".part");
        string unpacked = Path.Combine(DataFolder, "unpacking");
        try
        {
            using (HttpResponseMessage response = await Http.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? download.Bytes;
                await using Stream source = await response.Content.ReadAsStreamAsync(token);
                await using var file = new FileStream(archive, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
                byte[] buffer = new byte[1 << 20];
                long done = 0;
                long shown = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, token)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), token);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (done - shown >= 4_000_000 || done == total)
                    {
                        shown = done;
                        progress.Report(new RunnerStep(Loc.F("Runner.Downloading", download.Name, Megabytes(done), Megabytes(total)), (double)done / total));
                    }
                }
                if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(download.Sha512, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Loc.F("Runner.BadSum", download.Name));
            }
            progress.Report(new RunnerStep(Loc.F("Runner.Unpacking", download.Name), null));
            if (Directory.Exists(unpacked))
                Directory.Delete(unpacked, recursive: true);
            Directory.CreateDirectory(unpacked);
            // tar keeps the links and the rights to run of Proton, which it needs.
            var tar = new ProcessStartInfo("tar") { UseShellExecute = false, RedirectStandardError = true };
            tar.ArgumentList.Add("-xf");
            tar.ArgumentList.Add(archive);
            tar.ArgumentList.Add("-C");
            tar.ArgumentList.Add(unpacked);
            using (Process unpack = Process.Start(tar) ?? throw new InvalidOperationException("tar"))
            {
                string errors = await unpack.StandardError.ReadToEndAsync(token);
                await unpack.WaitForExitAsync(token);
                if (unpack.ExitCode != 0)
                    throw new IOException("tar: " + errors.Trim());
            }
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(Path.Combine(unpacked, folderInArchive), target);
            ClientLog.Write($"Installed {download.Name} in {target}");
        }
        finally
        {
            TryDelete(() => File.Delete(archive));
            TryDelete(() => { if (Directory.Exists(unpacked)) Directory.Delete(unpacked, recursive: true); });
        }
    }

    private static void TryDelete(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    // The script makes the prefix with what it would start the game with; for Proton, umu downloads the runtime.
    private static async Task PrepareAsync(string gameDirectory, string choice, IProgress<RunnerStep> progress, CancellationToken token)
    {
        progress.Report(new RunnerStep(Loc.T("Runner.Preparing"), null));
        var start = new ProcessStartInfo("bash")
        {
            WorkingDirectory = gameDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(gameDirectory, GameLauncher.LinuxScript));
        start.ArgumentList.Add("--prepare");
        start.Environment["COMMANDERS_RUNNER"] = choice;
        using Process prepare = Process.Start(start) ?? throw new InvalidOperationException("bash");
        var tail = new Queue<string>();
        void Line(object? sender, DataReceivedEventArgs line)
        {
            if (string.IsNullOrWhiteSpace(line.Data))
                return;
            ClientLog.Write("prepare: " + line.Data);
            lock (tail)
            {
                tail.Enqueue(line.Data.Trim());
                if (tail.Count > 5)
                    tail.Dequeue();
            }
        }
        prepare.OutputDataReceived += Line;
        prepare.ErrorDataReceived += Line;
        prepare.BeginOutputReadLine();
        prepare.BeginErrorReadLine();
        try
        {
            await prepare.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            prepare.Kill(entireProcessTree: true);
            throw;
        }
        if (prepare.ExitCode != 0 || !HasPrefix(choice))
        {
            string last;
            lock (tail)
                last = tail.Count > 0 ? tail.Last() : $"exit code {prepare.ExitCode}";
            throw new IOException(last);
        }
    }
}
