using System.Text;

namespace Lobby.Client.Services;

/// <summary>
/// What the client does to the Zero Hour folder it was unpacked into: it takes away the clients of the
/// older kits, which their launchers would still start, and on Linux it puts itself in the menu of the
/// desktop, where Steam also finds it to add it as a game of its own.
/// </summary>
public static class KitSetup
{
    /// <summary>Only for a client of a kit, which sits in the Zero Hour folder next to the game.</summary>
    public static void Run(string gameDirectory)
    {
        string here = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (!string.Equals(Path.GetFullPath(here), Path.GetFullPath(Path.TrimEndingDirectorySeparator(gameDirectory)), StringComparison.Ordinal))
            return;
        RemoveOldClients(here);
        if (OperatingSystem.IsLinux())
            AddToMenu(here);
    }

    /// <summary>The lobby clients of the kits before Commanders Online had its own name, and their launchers.</summary>
    private static void RemoveOldClients(string folder)
    {
        foreach (string name in new[] { "lobby-client", "lobby-client-windows" })
        {
            string path = Path.Combine(folder, name);
            try
            {
                if (!Directory.Exists(path))
                    continue;
                Directory.Delete(path, recursive: true);
                ClientLog.Write("Removed " + path + " of an older kit");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        foreach (string name in new[] { "run-lobby-client.sh", "Commanders Online.bat", "Commanders.bat" })
            Remove(Path.Combine(folder, name));
    }

    private static void Remove(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;
            File.Delete(path);
            ClientLog.Write("Removed " + path + " of an older kit");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>~/.local/share/applications/commanders-online.desktop, with the icon next to the settings.</summary>
    private static void AddToMenu(string folder)
    {
        string? program = Environment.ProcessPath;
        if (program is null || !File.Exists(program))
            return;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".local", "share");
        string applications = Path.Combine(data, "applications");
        string entry = Path.Combine(applications, "commanders-online.desktop");
        string icon = Path.Combine(AppSettings.MainFolder, "CommandersOnline.png");
        try
        {
            Directory.CreateDirectory(AppSettings.MainFolder);
            using (Stream? source = typeof(KitSetup).Assembly.GetManifestResourceStream("CommandersOnline.png"))
            {
                if (source is not null && !File.Exists(icon))
                {
                    using FileStream target = File.Create(icon);
                    source.CopyTo(target);
                }
            }
            var text = new StringBuilder();
            text.Append("[Desktop Entry]\n");
            text.Append("Type=Application\n");
            text.Append("Name=Commanders Online\n");
            text.Append("Comment=Zero Hour games on a server\n");
            text.Append("Exec=\"").Append(EscapeExecPath(program)).Append("\"\n");
            text.Append("Path=").Append(EscapeValue(folder)).Append('\n');
            text.Append("Icon=").Append(EscapeValue(icon)).Append('\n');
            text.Append("Terminal=false\n");
            text.Append("Categories=Game;\n");
            string content = text.ToString();
            // Written again only when the kit moved or the entry is gone.
            if (File.Exists(entry) && File.ReadAllText(entry) == content)
                return;
            Directory.CreateDirectory(applications);
            File.WriteAllText(entry, content);
            ClientLog.Write("Added Commanders Online to the menu of the desktop: " + entry);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ClientLog.Write("Could not add Commanders Online to the menu of the desktop: " + exception.Message);
        }
    }

    /// <summary>A value of a desktop entry, where a backslash is written twice.</summary>
    private static string EscapeValue(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal);

    /// <summary>
    /// A path in double quotes on the Exec line: the quote, the backtick, the dollar and the backslash get a
    /// backslash before them, which the value then writes twice, and a percent sign is written twice.
    /// </summary>
    private static string EscapeExecPath(string path)
    {
        var quoted = new StringBuilder();
        foreach (char c in path)
        {
            if (c is '"' or '`' or '$' or '\\')
                quoted.Append('\\');
            quoted.Append(c);
        }
        return EscapeValue(quoted.ToString()).Replace("%", "%%", StringComparison.Ordinal);
    }
}
