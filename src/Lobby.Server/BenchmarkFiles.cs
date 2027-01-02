using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Lobby.Contracts;

namespace Lobby.Server;

/// <summary>
/// A recording of the BENCHMARK of the settings as its header tells it (tools/benchmark/make-benchmark.py): the name of its
/// files without the protocol, the game it was made for (empty in the first one's), the checksum of the data it needs, 8 hex
/// digits, and its map.
/// </summary>
public sealed record BenchmarkRecording(string Name, int Protocol, string Game, string DataChecksum, string Map);

/// <summary>
/// The recordings of the benchmark of the game in the browser, which the site keeps gzipped as
/// site/benchmark/&lt;name&gt;.bin.gz: a browser that takes gzip gets the file as it is, with Content-Encoding gzip, and
/// unpacks it itself (24 MB of a battle are 13 MB on the way); one that does not gets it unpacked here.
/// </summary>
public static partial class BenchmarkFiles
{
    public const string Route = "/benchmark/{name}";

    [GeneratedRegex(@"^([a-z0-9-]+)-p([0-9]{1,4})-v2\.bin\.gz$")]
    private static partial Regex RecordingName();

    /// <summary>The recordings of the site that the settings play, &lt;name&gt;-p&lt;protocol&gt;-v2.bin.gz, by their headers.</summary>
    public static IReadOnlyList<BenchmarkRecording> Read(string site, ILogger log)
    {
        var recordings = new List<BenchmarkRecording>();
        string folder = site.Length > 0 ? Path.Combine(Path.GetFullPath(site), "benchmark") : "";
        if (folder.Length == 0 || !Directory.Exists(folder))
            return recordings;
        foreach (string file in Directory.GetFiles(folder).Order(StringComparer.Ordinal))
        {
            Match name = RecordingName().Match(Path.GetFileName(file));
            if (!name.Success)
                continue;
            string game = "", checksum = "", map = "", options = "";
            try
            {
                // The lines of the header, before the records of the broadcast.
                using var lines = new StreamReader(new GZipStream(File.OpenRead(file), CompressionMode.Decompress), Encoding.Latin1);
                for (int i = 0; i < 1000 && lines.ReadLine() is string line && line != "#broadcast"; ++i)
                {
                    int equals = line.IndexOf('=');
                    string value = line[(equals + 1)..].Trim();
                    switch (equals < 0 ? "" : line[..equals])
                    {
                        case "#game": game = value; break;
                        case "#map": map = value; break;
                        case "dataChecksum": checksum = value.ToUpperInvariant(); break;
                        case "gameOptions": options = value; break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                log.LogWarning("The recording {File} cannot be read ({Error})", file, e.Message);
                continue;
            }
            if (map.Length == 0)
                map = MapOf(options);
            recordings.Add(new BenchmarkRecording(name.Groups[1].Value, int.Parse(name.Groups[2].Value, CultureInfo.InvariantCulture), game, checksum, map));
        }
        return recordings;
    }

    /// <summary>
    /// The recording that a game plays: an engine takes only one of its own data, so the one made for the game when its data
    /// are still those, else one of another game with the same data, as a mod of pictures alone has. Null for none: the
    /// game has no benchmark, rather than one that its engine refuses.
    /// </summary>
    public static BenchmarkInfo? For(GameEntry game, IReadOnlyList<BenchmarkRecording> recordings)
    {
        BenchmarkRecording? found = recordings
            .Where(r => game.DataChecksum.Length > 0 ? r.DataChecksum == game.DataChecksum.ToUpperInvariant() : r.Game == game.Id)
            .OrderByDescending(r => r.Game == game.Id).ThenByDescending(r => r.Protocol).FirstOrDefault();
        return found is null ? null : new BenchmarkInfo(found.Name, found.Map);
    }

    /// <summary>The name of the map in the options of a game, "M=00maps/destruction station;", as "Destruction Station".</summary>
    private static string MapOf(string options)
    {
        string path = options.Split(';').FirstOrDefault(o => o.StartsWith("M=", StringComparison.Ordinal)) ?? "";
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(path[(path.LastIndexOf('/') + 1)..]);
    }

    public static IResult Get(string name, HttpContext context, string site)
    {
        if (!name.EndsWith(".bin", StringComparison.Ordinal) || !MapFolders.IsPlainName(name))
            return Results.NotFound();
        string packed = Path.Combine(site, "benchmark", name + ".gz");
        if (!File.Exists(packed))
            return Results.NotFound();
        context.Response.Headers.Vary = "Accept-Encoding";
        // A recording keeps its name from one kit to the next: no cache may hand out the one of before without asking
        // (Cloudflare kept a .bin for hours and a browser for four), and the answer to asking is short while it is the same.
        context.Response.Headers.CacheControl = "no-cache";
        if (context.Request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Headers.ContentEncoding = "gzip";
            return Results.File(packed, "application/octet-stream");
        }
        return Results.Stream(new GZipStream(File.OpenRead(packed), CompressionMode.Decompress), "application/octet-stream");
    }
}
