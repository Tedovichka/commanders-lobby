using System.Diagnostics.CodeAnalysis;

namespace Lobby.Contracts;

/// <summary>
/// The folder of a custom map under Maps of the game and the names of its files, as they come from the lobby: each
/// a name of its own and never a path, so that the files of a map land in its folder and nowhere else.
/// </summary>
public static class MapFolders
{
    // The characters that Windows takes in no name, besides the control characters; Linux takes them, but a map
    // goes to clients on both.
    private static readonly char[] Forbidden = { '/', '\\', ':', '*', '?', '"', '<', '>', '|' };

    /// <summary>A name of one folder or file: not rooted, without separators, "." or "..", and with no character that a system refuses in a name.</summary>
    public static bool IsPlainName([NotNullWhen(true)] string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 255 && name != "." && !name.Contains("..") && !Path.IsPathRooted(name)
        && name.IndexOfAny(Forbidden) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.Any(char.IsControl);

    /// <summary>The full path of a name in a folder, or null when the name is no plain one or would lead out of the folder.</summary>
    public static string? Inside(string folder, string? name)
    {
        if (!IsPlainName(name))
            return null;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string path = Path.GetFullPath(Path.Combine(root, name));
        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? path : null;
    }
}
