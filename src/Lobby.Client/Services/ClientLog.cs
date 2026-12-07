using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace Lobby.Client.Services;

/// <summary>
/// The log of the client in its folder: how it started and every error that nothing caught. The client
/// has no console on Windows, so without it a crash would leave nothing for a player to send.
/// The log of the start before stays as commanders-online.prev.log, for a client that crashed and started again.
/// </summary>
public static class ClientLog
{
    private static readonly object Lock = new();

    public static string FilePath => Path.Combine(AppSettings.Folder, "commanders-online.log");

    public static string PreviousPath => Path.Combine(AppSettings.Folder, "commanders-online.prev.log");

    /// <summary>The version of the client, with the commit it was built from.</summary>
    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    /// <summary>Starts the log anew, or goes on with it: the window after a crash keeps the log of the start that crashed.</summary>
    public static void Start(string[] args, bool anew = true)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            if (anew && File.Exists(FilePath))
                File.Move(FilePath, PreviousPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        Write($"Commanders Online {Version} on {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, arguments: {string.Join(' ', args)}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("An error nothing caught, the client ends: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => Write("An error of a background task: " + e.Exception);
    }

    /// <summary>Errors in the handlers of the interface, which Avalonia would rethrow.</summary>
    public static void WatchInterface() =>
        Dispatcher.UIThread.UnhandledException += (_, e) => Write("An error in the interface: " + e.Exception);

    public static void Write(string line)
    {
        lock (Lock)
        {
            try
            {
                File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {line}{Environment.NewLine}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
