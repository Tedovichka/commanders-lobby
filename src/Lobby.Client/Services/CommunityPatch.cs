namespace Lobby.Client.Services;

/// <summary>
/// The Community Patch of TheSuperHackers, which the games of Commanders Online load on top of Zero Hour,
/// on the clients and on the servers alike: the server rejects a game of other data. The kit brings its
/// archives in CommandersOnlinePatch, next to the game: the ones of every language and the ones for all,
/// as .copatch files, since Zero Hour loads every .big below its folder, the original game too. The
/// game takes one folder with -mod and every archive below it, so the client puts the archives for all
/// and those of the language of the installed game into a folder of its own as .big, and names that.
/// </summary>
public static class CommunityPatch
{
    /// <summary>The folder of the kit with the archives of the patch, in the Zero Hour folder.</summary>
    public const string KitFolder = "CommandersOnlinePatch";

    /// <summary>The extension of the archives in the kit, which no game loads by itself.</summary>
    public const string KitExtension = ".copatch";

    // The languages of the patch, as the language archives of Zero Hour name them, English last: an
    // installation of another language may have the English archives too.
    internal static readonly string[] Languages =
        { "Arabic", "Brazilian", "Chinese", "French", "German", "Italian", "Korean", "Polish", "Russian", "Spanish", "English" };

    private const string LanguageArchive = "600_900_SuperPatch_CoreAudio";
    private const string LanguageTexts = "600_900_SuperPatch_CoreLang";

    /// <summary>The language of the installed game: the first of whose archive the Zero Hour folder has one.</summary>
    public static string LanguageOf(string gameDirectory) =>
        Languages.FirstOrDefault(language => File.Exists(Path.Combine(gameDirectory, language + "ZH.big"))) ?? "English";

    /// <summary>
    /// The folder of the patch for the game, made or brought up to date from the kit, or null when the kit
    /// has no patch. The folder holds the archives for all languages and those of the language of the game.
    /// </summary>
    public static string? Prepare(string gameDirectory)
    {
        string source = Path.Combine(gameDirectory, KitFolder);
        if (!Directory.Exists(source))
            return null;
        // The kit v60 brought them as .big, which every game in the folder loaded.
        foreach (string loaded in Directory.EnumerateFiles(source, "*.big"))
        {
            try
            {
                File.Delete(loaded);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ClientLog.Write("Could not remove an archive of the patch from the game folder: " + exception.Message);
            }
        }
        string language = LanguageOf(gameDirectory);
        string target = Path.Combine(AppSettings.MainFolder, "patch", language);
        try
        {
            Directory.CreateDirectory(target);
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(source, "*" + KitExtension))
            {
                string name = Path.ChangeExtension(Path.GetFileName(file), ".big");
                if (!BelongsTo(name, language))
                    continue;
                wanted.Add(name);
                string copy = Path.Combine(target, name);
                var from = new FileInfo(file);
                var to = new FileInfo(copy);
                if (!to.Exists || to.Length != from.Length || to.LastWriteTimeUtc != from.LastWriteTimeUtc)
                {
                    File.Copy(file, copy, overwrite: true);
                    File.SetLastWriteTimeUtc(copy, from.LastWriteTimeUtc);
                }
            }
            // Archives of an older patch, or of another language, would load as well.
            foreach (string file in Directory.EnumerateFiles(target, "*.big"))
            {
                if (!wanted.Contains(Path.GetFileName(file)))
                    File.Delete(file);
            }
            ClientLog.Write($"The Community Patch for {language}: {wanted.Count} archives in {target}");
            return target;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ClientLog.Write("Could not prepare the Community Patch: " + exception.Message);
            return null;
        }
    }

    // The archives for all languages, and the audio and texts of this one.
    private static bool BelongsTo(string archive, string language)
    {
        string name = Path.GetFileNameWithoutExtension(archive);
        foreach (string prefix in new[] { LanguageArchive, LanguageTexts })
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length)
                return name[prefix.Length..].Equals(language, StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    /// <summary>The folder as the game under Wine sees it: Z: is the root of Linux.</summary>
    public static string ForGame(string folder) =>
        OperatingSystem.IsWindows() ? folder : "Z:" + folder.Replace('/', '\\');
}
