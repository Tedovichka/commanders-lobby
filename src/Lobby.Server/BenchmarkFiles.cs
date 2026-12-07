using System.IO.Compression;
using Lobby.Contracts;

namespace Lobby.Server;

/// <summary>
/// The recordings of the benchmark of the game in the browser, which the site keeps gzipped as
/// site/benchmark/&lt;name&gt;.bin.gz: a browser that takes gzip gets the file as it is, with Content-Encoding gzip, and
/// unpacks it itself (24 MB of a battle are 13 MB on the way); one that does not gets it unpacked here.
/// </summary>
public static class BenchmarkFiles
{
    public const string Route = "/benchmark/{name}";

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
