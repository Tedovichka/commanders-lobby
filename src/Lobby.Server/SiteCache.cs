using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticFiles;

namespace Lobby.Server;

/// <summary>
/// How long the browsers keep the files of the site. Those whose address names their version never change: the engine
/// page of a commit (/engine/&lt;commit&gt;/) and that of a game with an engine of its own (/engine/&lt;engine&gt;-&lt;hash&gt;/),
/// the scripts of a build of the web lobby (/app/assets/, named by their hash), and
/// an archive of the Community Patch asked for with the hash of its content (?v=, as patch/index.json names them). They
/// are kept for a year without asking again: a page loaded again takes them from the browser instead of the 45 MB of
/// the patch and the engine, whose ETag Cloudflare weakens when it compresses, so that asking again downloaded them whole.
/// The archives of a mod live under the folder of their version (/mods/&lt;id&gt;/&lt;version&gt;/, as its index.json names
/// it), and never change there either. The rest, the pages and the indexes that name the versions, the browser asks for
/// again as before.
/// </summary>
public static partial class SiteCache
{
    public const string ForGood = "public, max-age=31536000, immutable";

    /// <summary>
    /// The apps of /download/ (CommandersOnline.exe, android/CommandersOnline.apk, the index that names them) keep their
    /// address from one version to the next. Without a Cache-Control Cloudflare kept such a file 2 hours at its edge, and
    /// the browsers 4 hours: once the site gave the APK 0.2 for 2 hours after the APK 0.3 was deployed. With
    /// no-cache Cloudflare and the browsers still keep the file, but ask the site with its ETag before each download, and
    /// the site answers 304 while it is the same.
    /// </summary>
    public const string AskFirst = "no-cache";

    public static void Prepare(StaticFileResponseContext context)
    {
        string path = context.Context.Request.Path.Value ?? "";
        if (ForGoodPath(path, context.Context.Request.Query.ContainsKey("v")))
            context.Context.Response.Headers.CacheControl = ForGood;
        else if (AskFirstPath(path))
            context.Context.Response.Headers.CacheControl = AskFirst;
    }

    /// <summary>Whether the file at this path is an app of the site, whose address stays when its version changes.</summary>
    public static bool AskFirstPath(string path) => path.StartsWith("/download/", StringComparison.Ordinal);

    /// <summary>Whether the file at this path never changes under its address; versioned: the request names a ?v=.</summary>
    public static bool ForGoodPath(string path, bool versioned) =>
        EnginePage().IsMatch(path) || path.StartsWith("/app/assets/", StringComparison.Ordinal)
        || (versioned && (path.StartsWith("/patch/", StringComparison.Ordinal) || path.StartsWith("/tpatch/", StringComparison.Ordinal))
            && (path.EndsWith(".big", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ani", StringComparison.OrdinalIgnoreCase)))
        || ModArchive().IsMatch(path);

    [GeneratedRegex("^/engine/(?:[a-z][a-z0-9]*-)?[0-9a-f]{7,40}/")]
    private static partial Regex EnginePage();

    [GeneratedRegex("^/mods/[a-z0-9-]+/[^/]+/[^/]+\\.big$", RegexOptions.IgnoreCase)]
    private static partial Regex ModArchive();
}
