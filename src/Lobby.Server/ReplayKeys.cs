using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lobby.Server;

// The keys of a replay: the saves of its match, one for every half minute of the game, that its game server left beside the
// replay (server.cfg.rep.keys, ServerReplay.h of the engine). A playback goes to another moment from the nearest key before
// it, in about a second; without keys it steps the logic of the whole game up to there. The node sends them to the lobby
// after the replay, slowly (PacedContent), and the lobby keeps them beside it (ReplayStore). The node that plays a replay
// fetches them while the replay plays already: the game server looks into the folder at every seek.

/// <summary>The files of the keys, named by their logic frame and their place in the replay.</summary>
public static partial class ReplayKeys
{
    /// <summary>What the folder of the keys adds to the name of the replay they belong to.</summary>
    public const string FolderSuffix = ".keys";

    /// <summary>One key at most.</summary>
    public const long MaxKeyBytes = 24L << 20;

    /// <summary>The keys of one replay at most: ten hours of a game.</summary>
    public const int MaxKeys = 1200;

    [GeneratedRegex(@"^[0-9]{10}-[0-9]{10}\.key\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    public static bool IsName(string name) => Name().IsMatch(name);

    /// <summary>The names of the keys of a folder by their frames; none for a folder that is not there.</summary>
    public static IReadOnlyList<string> NamesIn(string folder)
    {
        try
        {
            return Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.key").Select(f => Path.GetFileName(f)!).Where(IsName).Order(StringComparer.Ordinal).ToList()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The keys in the order they go over the wire: every 32nd, then those in the middle between them, and so on. With the
    /// first few of them every moment of the game is near one.
    /// </summary>
    public static IEnumerable<string> CoarseFirst(IReadOnlyList<string> names)
    {
        const int First = 32;
        for (int i = 0; i < names.Count; i += First)
            yield return names[i];
        for (int step = First; step > 1; step /= 2)
        {
            for (int i = step / 2; i < names.Count; i += step)
                yield return names[i];
        }
    }

    /// <summary>Removes the keys of a folder, what is left of those half written, and the folder once it is empty.</summary>
    public static void Drop(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (string file in Directory.EnumerateFiles(folder))
        {
            string name = Path.GetFileName(file);
            if (IsName(name) || name.EndsWith(".part", StringComparison.Ordinal))
                File.Delete(file);
        }
        if (!Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
    }

    /// <summary>
    /// Sends the keys of a folder that the lobby has not yet, one after the other. Refused: a lobby of before the keys. Kept:
    /// it does not keep the replay, so nobody needs its keys.
    /// </summary>
    public static async Task<ReplayUploader.Outcome> UploadAsync(HttpClient http, Uri lobby, string nodeKey, Guid matchId, string folder,
        long bytesPerSecond, CancellationToken stop)
    {
        IReadOnlyList<string> names = NamesIn(folder);
        if (names.Count == 0)
            return ReplayUploader.Outcome.Stored;
        try
        {
            HashSet<string> there;
            using (HttpRequestMessage ask = Request(HttpMethod.Get, lobby, NodeRoutes.ReplayKeysUrl(matchId), nodeKey))
            using (HttpResponseMessage answer = await http.SendAsync(ask, stop))
            {
                if (answer.StatusCode == HttpStatusCode.Gone)
                    return ReplayUploader.Outcome.Kept;
                if (!answer.IsSuccessStatusCode)
                    return Missed(answer.StatusCode);
                there = [.. await answer.Content.ReadFromJsonAsync<string[]>(stop) ?? []];
            }
            foreach (string name in CoarseFirst(names))
            {
                if (there.Contains(name))
                    continue;
                byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(folder, name), stop);
                using HttpRequestMessage send = Request(HttpMethod.Post, lobby, NodeRoutes.ReplayKeyUrl(matchId, name), nodeKey);
                send.Content = new PacedContent(bytes, bytesPerSecond);
                using HttpResponseMessage taken = await http.SendAsync(send, stop);
                if (!taken.IsSuccessStatusCode)
                    return Missed(taken.StatusCode);
            }
            return ReplayUploader.Outcome.Stored;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or UnauthorizedAccessException
            || (exception is TaskCanceledException && !stop.IsCancellationRequested))
        {
            return ReplayUploader.Outcome.Failed;
        }
    }

    /// <summary>
    /// Fetches the keys of a replay into a folder, four at a time, while wanted says that its playback still runs. A key is
    /// there whole or not at all. Comes back with how many came.
    /// </summary>
    public static async Task<int> FetchAsync(HttpClient http, Uri lobby, string nodeKey, Guid matchId, string folder, Func<bool> wanted, CancellationToken stop)
    {
        string[] names;
        using (HttpRequestMessage ask = Request(HttpMethod.Get, lobby, NodeRoutes.ReplayKeysUrl(matchId), nodeKey))
        using (HttpResponseMessage answer = await http.SendAsync(ask, stop))
        {
            if (!answer.IsSuccessStatusCode)
                return 0;
            names = await answer.Content.ReadFromJsonAsync<string[]>(stop) ?? [];
        }
        names = names.Where(IsName).Order(StringComparer.Ordinal).ToArray();
        if (names.Length == 0 || !wanted())
            return 0;
        Directory.CreateDirectory(folder);
        int came = 0;
        await Parallel.ForEachAsync(CoarseFirst(names), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop }, async (name, cancel) =>
        {
            if (!wanted())
                return;
            using HttpRequestMessage ask = Request(HttpMethod.Get, lobby, NodeRoutes.ReplayKeyUrl(matchId, name), nodeKey);
            using HttpResponseMessage answer = await http.SendAsync(ask, cancel);
            if (!answer.IsSuccessStatusCode)
                return;
            byte[] bytes = await answer.Content.ReadAsByteArrayAsync(cancel);
            if (!wanted())
                return;
            string part = Path.Combine(folder, name + ".part");
            await File.WriteAllBytesAsync(part, bytes, cancel);
            File.Move(part, Path.Combine(folder, name), overwrite: true);
            Interlocked.Increment(ref came);
        });
        return came;
    }

    private static HttpRequestMessage Request(HttpMethod method, Uri lobby, string route, string nodeKey)
    {
        var request = new HttpRequestMessage(method, new Uri(lobby, route.TrimStart('/')));
        request.Headers.Add(NodeRoutes.KeyHeader, nodeKey);
        return request;
    }

    private static ReplayUploader.Outcome Missed(HttpStatusCode status) =>
        (int)status is >= 400 and < 500 and not (408 or 429) ? ReplayUploader.Outcome.Refused : ReplayUploader.Outcome.Failed;
}

/// <summary>Bytes that go out no faster than a rate: the games of the node share its line with them.</summary>
public sealed class PacedContent(byte[] bytes, long bytesPerSecond) : HttpContent
{
    private const int Piece = 16 * 1024;

    protected override bool TryComputeLength(out long length)
    {
        length = bytes.Length;
        return true;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancel)
    {
        long start = Environment.TickCount64;
        for (int at = 0; at < bytes.Length; at += Piece)
        {
            await stream.WriteAsync(bytes.AsMemory(at, Math.Min(Piece, bytes.Length - at)), cancel);
            if (bytesPerSecond <= 0)
                continue;
            await stream.FlushAsync(cancel);
            long due = start + (at + Piece) * 1000L / bytesPerSecond;
            long now = Environment.TickCount64;
            if (due > now)
                await Task.Delay((int)Math.Min(1000, due - now), cancel);
        }
    }
}
