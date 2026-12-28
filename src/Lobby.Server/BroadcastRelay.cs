using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

/// <summary>
/// The relay of the broadcasts that spectators watch. The game server of a game sends its broadcast
/// as it plays, as the body of one request that lasts the whole game (POST /relay/{game}). The relay
/// holds it back by the delay of the spectators and gives it to each of them (GET
/// /relay/{game}/watch/{user}), so a game server does the same work for one spectator as for a
/// thousand. The records of the stream are described in Broadcast.h of the game; the relay reads only
/// their size and kind. A spectator starts with the newest keyframe that the delay let out.
/// </summary>
public sealed class BroadcastRelay
{
    public const string ContentType = "application/x-commanders-broadcast";
    public const string TokenHeader = "X-Relay-Token";
    public const string TicketHeader = "X-Watch-Ticket";

    /// <summary>The versions of the stream that the relay takes: 2 adds the checksum of the data of the game to the hello.</summary>
    private const int FirstVersion = 1;
    private const int LastVersion = 2;
    /// <summary>The rate that hellos of version 1 said, whatever the game stepped; their spectators take their own.</summary>
    private const int VersionOneFramesPerSecond = 60;
    private const int MaxRecord = 16 * 1024 * 1024;
    private const byte Hello = 1;
    private const byte Keyframe = 2;
    private const byte Frame = 3;
    private const byte Wait = 4;
    private const byte End = 5;
    private const int EndServerLost = 2;

    /// <summary>A broadcast that ended stays this long after its last record went out, for spectators who come late.</summary>
    private static readonly TimeSpan KeepEnded = TimeSpan.FromSeconds(30);

    private sealed record Record(long Index, byte Kind, bool ChainStart, long Arrived, byte[] Bytes);

    private sealed class Broadcast
    {
        public required Guid Id { get; init; }
        public required string Token { get; init; }
        public required TimeSpan Delay { get; init; }
        public object Lock { get; } = new();
        public List<Record> Records { get; } = new();
        /// <summary>The index of Records[0]: records before it are gone.</summary>
        public long First { get; set; }
        /// <summary>Records below this index went out to the spectators.</summary>
        public long Released { get; set; }
        /// <summary>Released keyframes that spectators may start with, oldest first.</summary>
        public List<long> Keyframes { get; } = new();
        public bool Ended { get; set; }
        public long EndedAt { get; set; }
        public CancellationTokenSource? Upload { get; set; }
        public Dictionary<Guid, int> Watchers { get; } = new();
        /// <summary>The hello of the game server: version, logic frames a second and, from version 2, the checksum of
        /// the data of the game. Null until it came.</summary>
        public (long Version, long FramesPerSecond, long DataChecksum)? ServerHello { get; set; }
        public TaskCompletionSource Changed { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public long Count => First + Records.Count;
        public Record At(long index) => Records[(int)(index - First)];
    }

    private readonly ConcurrentDictionary<Guid, Broadcast> _broadcasts = new();
    private readonly TimeProvider _time;
    private readonly IServer _server;
    private readonly LobbyOptions _options;
    private readonly ILogger<BroadcastRelay> _log;

    public BroadcastRelay(TimeProvider time, IServer server, IOptions<LobbyOptions> options, ILogger<BroadcastRelay> log)
    {
        _time = time;
        _server = server;
        _options = options.Value;
        _log = log;
    }

    /// <summary>Gets ready for the broadcast of a game.</summary>
    public void Open(Guid matchId, string token, int delaySeconds) =>
        _broadcasts.TryAdd(matchId, new Broadcast { Id = matchId, Token = token.ToUpperInvariant(), Delay = TimeSpan.FromSeconds(Math.Max(0, delaySeconds)) });

    /// <summary>The address at which the game server of a game sends its broadcast, or null when game servers cannot reach this service.</summary>
    public string? UploadUrl(Guid matchId)
    {
        string root = string.IsNullOrEmpty(_options.RelayUrl) ? LocalRoot() : _options.RelayUrl;
        // The game server reads an IPv4 address with a port, nothing else.
        if (!Uri.TryCreate(root, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttp || !IPAddress.TryParse(uri.Host, out IPAddress? ip)
            || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            _log.LogWarning("RelayUrl {Url} is not http://<IPv4 address>, games have no spectators", root);
            return null;
        }
        return $"http://{ip}:{uri.Port}{uri.AbsolutePath.TrimEnd('/')}/relay/{matchId:N}";
    }

    /// <summary>This service on the loopback address with the port it listens on: game servers run beside it.</summary>
    private string LocalRoot()
    {
        foreach (string address in _server.Features.Get<IServerAddressesFeature>()?.Addresses ?? Array.Empty<string>())
        {
            string plain = address.Replace("://+", "://0.0.0.0", StringComparison.Ordinal).Replace("://*", "://0.0.0.0", StringComparison.Ordinal)
                .Replace("[::]", "0.0.0.0", StringComparison.Ordinal);
            if (Uri.TryCreate(plain, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttp)
                return $"http://127.0.0.1:{uri.Port}";
        }
        return "http://127.0.0.1:5080";
    }

    /// <summary>The ticket of one user for one game: the relay checks it without remembering it, also after a restart.</summary>
    public string? TicketFor(Guid matchId, Guid userId)
    {
        if (!_broadcasts.TryGetValue(matchId, out Broadcast? broadcast))
            return null;
        return Ticket(broadcast, userId);
    }

    /// <summary>Whether a ticket is the one of a spectator of the broadcast of a game.</summary>
    public bool IsTicket(Guid matchId, Guid userId, string ticket)
    {
        if (!_broadcasts.TryGetValue(matchId, out Broadcast? broadcast))
            return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(ticket.ToUpperInvariant()), Encoding.ASCII.GetBytes(Ticket(broadcast, userId)));
    }

    private static string Ticket(Broadcast broadcast, Guid userId) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.ASCII.GetBytes(broadcast.Token), userId.ToByteArray()))[..16];

    /// <summary>The spectators of a game, and the users among them.</summary>
    public int WatcherCount(Guid matchId)
    {
        if (!_broadcasts.TryGetValue(matchId, out Broadcast? broadcast))
            return 0;
        lock (broadcast.Lock)
            return broadcast.Watchers.Values.Sum();
    }

    public IReadOnlyList<Guid> Watchers(Guid matchId)
    {
        if (!_broadcasts.TryGetValue(matchId, out Broadcast? broadcast))
            return Array.Empty<Guid>();
        lock (broadcast.Lock)
            return broadcast.Watchers.Keys.ToList();
    }

    /// <summary>The game is over or its server failed. The spectators see what came, then the end.</summary>
    public void Close(Guid matchId)
    {
        if (!_broadcasts.TryGetValue(matchId, out Broadcast? broadcast))
            return;
        lock (broadcast.Lock)
        {
            if (broadcast.Ended)
                return;
            broadcast.Ended = true;
            broadcast.Records.Add(new Record(broadcast.Count, End, false, _time.GetTimestamp(), EndRecord(EndServerLost)));
        }
        // A game server that still sends, while its players look at the result, sends into nothing.
    }

    /// <summary>Why the broadcast of a game with this token is not taken, as a status of HTTP, or 0 when it is.</summary>
    public int Refusal(Guid matchId, string token)
    {
        if (!_broadcasts.TryGetValue(matchId, out Broadcast? broadcast))
            return StatusCodes.Status404NotFound;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(token.ToUpperInvariant()), Encoding.ASCII.GetBytes(broadcast.Token)))
            return StatusCodes.Status403Forbidden;
        return broadcast.Ended ? StatusCodes.Status410Gone : 0;
    }

    /// <summary>The broadcast of a game server, until the game ends or the connection breaks.</summary>
    public async Task UploadAsync(Guid matchId, HttpContext context)
    {
        int refusal = Refusal(matchId, context.Request.Headers[TokenHeader].ToString());
        if (refusal != 0)
        {
            context.Response.StatusCode = refusal;
            return;
        }
        // The body lasts the whole game and is quiet while it waits for a player.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            size.MaxRequestBodySize = null;
        if (context.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } rate)
            rate.MinDataRate = null;
        int status = await ReceiveAsync(matchId, context.Request.BodyReader, context.RequestAborted);
        if (!context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
            context.Response.StatusCode = status;
    }

    /// <summary>
    /// The stream of the broadcast of a game, from its game server here or from the game node that runs it,
    /// until it ends or breaks. Comes back with the status of HTTP for the game server.
    /// </summary>
    public async Task<int> ReceiveAsync(Guid matchId, PipeReader reader, CancellationToken aborted)
    {
        if (!_broadcasts.TryGetValue(matchId, out Broadcast? broadcast))
            return StatusCodes.Status404NotFound;

        // A game server that lost the relay connects again; its new request replaces the old one.
        using var upload = new CancellationTokenSource();
        CancellationTokenSource? previous;
        lock (broadcast.Lock)
        {
            previous = broadcast.Upload;
            broadcast.Upload = upload;
        }
        previous?.Cancel();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(aborted, upload.Token);

        bool hello = false;
        bool chainStart = true;
        long records = 0;
        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(stop.Token);
                ReadOnlySequence<byte> buffer = result.Buffer;
                while (TryTakeRecord(ref buffer, out byte kind, out byte[]? record))
                {
                    if (record is null)
                    {
                        _log.LogWarning("The broadcast of game {Match} has a record of an impossible size", matchId);
                        return StatusCodes.Status400BadRequest;
                    }
                    if (!hello)
                    {
                        int next = BroadcastHeader;
                        long version = kind == Hello ? ReadVarint(record, BroadcastHeader, out next) : -1;
                        if (version < FirstVersion || version > LastVersion)
                        {
                            _log.LogWarning("The broadcast of game {Match} does not start with a hello of version {First} to {Last}", matchId, FirstVersion, LastVersion);
                            return StatusCodes.Status400BadRequest;
                        }
                        long rate = ReadVarint(record, next, out next);
                        ReadVarint(record, next, out next); // The delay, 0 from a game server.
                        long checksum = version >= 2 ? ReadVarint(record, next, out _) : -1;
                        lock (broadcast.Lock)
                        {
                            broadcast.ServerHello = (version, rate, checksum);
                            TaskCompletionSource changed = broadcast.Changed;
                            broadcast.Changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            changed.TrySetResult();
                        }
                        hello = true;
                        continue;
                    }
                    // Frames before the first keyframe of a connection have nothing to build on, but events alone build on
                    // nothing: a playback that seeks says with them how far it is.
                    if (kind == Keyframe || (!chainStart && kind is Frame or End) || (kind == Frame && IsEventsOnly(record)))
                    {
                        Append(broadcast, kind, kind == Keyframe && chainStart, record);
                        chainStart = chainStart && kind != Keyframe;
                        ++records;
                    }
                }
                reader.AdvanceTo(buffer.Start, buffer.End);
                if (result.IsCompleted)
                    break;
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or BadHttpRequestException)
        {
            // The game server went away, or connected again.
        }
        finally
        {
            lock (broadcast.Lock)
            {
                if (broadcast.Upload == upload)
                    broadcast.Upload = null;
            }
        }
        _log.LogInformation("The broadcast of game {Match} sent {Records} records", matchId, records);
        return StatusCodes.Status200OK;
    }

    private void Append(Broadcast broadcast, byte kind, bool chainStart, byte[] record)
    {
        lock (broadcast.Lock)
        {
            if (broadcast.Ended)
                return;
            broadcast.Records.Add(new Record(broadcast.Count, kind, chainStart, _time.GetTimestamp(), record));
            if (kind == End)
                broadcast.Ended = true;
        }
    }

    /// <summary>A spectator watches, until the broadcast ends or the spectator goes.</summary>
    public async Task WatchAsync(Guid matchId, Guid userId, HttpContext context)
    {
        if (!_broadcasts.TryGetValue(matchId, out Broadcast? broadcast))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        string ticket = context.Request.Headers[TicketHeader].ToString().ToUpperInvariant();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(ticket), Encoding.ASCII.GetBytes(Ticket(broadcast, userId))))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        lock (broadcast.Lock)
        {
            if (broadcast.Ended && broadcast.Released == broadcast.Count && broadcast.Keyframes.Count == 0)
            {
                context.Response.StatusCode = StatusCodes.Status410Gone;
                return;
            }
            broadcast.Watchers[userId] = broadcast.Watchers.GetValueOrDefault(userId) + 1;
        }

        CancellationToken stop = context.RequestAborted;
        context.Response.ContentType = ContentType;
        Stream body = context.Response.Body;
        try
        {
            // The hello of the stream as the game server said it: a spectator who comes before it waits for it.
            (long Version, long FramesPerSecond, long DataChecksum)? serverHello;
            while (true)
            {
                Task helloChanged;
                lock (broadcast.Lock)
                {
                    serverHello = broadcast.ServerHello;
                    helloChanged = broadcast.Changed.Task;
                    if (serverHello is not null || broadcast.Ended)
                        break;
                }
                await Task.WhenAny(helloChanged, Task.Delay(TimeSpan.FromSeconds(1), stop));
                stop.ThrowIfCancellationRequested();
            }
            await body.WriteAsync(HelloRecord(serverHello, (int)broadcast.Delay.TotalSeconds), stop);
            await body.FlushAsync(stop);
            long next = -1;
            long lastWrite = _time.GetTimestamp();
            var batch = new List<byte[]>();
            while (!stop.IsCancellationRequested)
            {
                Task changed;
                bool done = false;
                int waitSeconds = 0;
                batch.Clear();
                lock (broadcast.Lock)
                {
                    changed = broadcast.Changed.Task;
                    if (next < broadcast.First && broadcast.Keyframes.Count > 0)
                    {
                        // The start, or so far behind that the records are gone: on from the newest keyframe.
                        next = broadcast.Keyframes[^1];
                        batch.Add(broadcast.At(next).Bytes);
                        ++next;
                    }
                    if (next >= 0)
                    {
                        for (; next < broadcast.Released; ++next)
                        {
                            Record record = broadcast.At(next);
                            // A spectator in the stream has the view of a keyframe already, unless it starts a new chain.
                            if (record.Kind == Keyframe && !record.ChainStart)
                                continue;
                            batch.Add(record.Bytes);
                            done = done || record.Kind == End;
                        }
                    }
                    else
                    {
                        waitSeconds = SecondsUntilStart(broadcast);
                        // A game that ended before anything went out has nothing to show.
                        done = broadcast.Ended && broadcast.Released == broadcast.Count;
                        if (done)
                            batch.Add(EndRecord(EndServerLost));
                    }
                }
                if (batch.Count > 0)
                {
                    foreach (byte[] record in batch)
                        await body.WriteAsync(record, stop);
                    await body.FlushAsync(stop);
                    lastWrite = _time.GetTimestamp();
                }
                else if (_time.GetElapsedTime(lastWrite) >= TimeSpan.FromSeconds(1))
                {
                    // A sign of life while the delay fills or the game waits.
                    await body.WriteAsync(WaitRecord(waitSeconds), stop);
                    await body.FlushAsync(stop);
                    lastWrite = _time.GetTimestamp();
                }
                if (done)
                    break;
                await Task.WhenAny(changed, Task.Delay(TimeSpan.FromSeconds(1), _time, stop));
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // The spectator went away.
        }
        finally
        {
            lock (broadcast.Lock)
            {
                int left = broadcast.Watchers.GetValueOrDefault(userId) - 1;
                if (left > 0)
                    broadcast.Watchers[userId] = left;
                else
                    broadcast.Watchers.Remove(userId);
            }
        }
    }

    private int SecondsUntilStart(Broadcast broadcast)
    {
        for (long index = broadcast.Released; index < broadcast.Count; ++index)
        {
            Record record = broadcast.At(index);
            if (record.Kind == Keyframe)
            {
                TimeSpan left = broadcast.Delay - _time.GetElapsedTime(record.Arrived);
                return Math.Max(1, (int)Math.Ceiling(left.TotalSeconds));
            }
        }
        return Math.Max(1, (int)broadcast.Delay.TotalSeconds);
    }

    /// <summary>Lets out what the delay allows and forgets what nobody needs. Called many times a second.</summary>
    public void Pump()
    {
        foreach (Broadcast broadcast in _broadcasts.Values)
        {
            lock (broadcast.Lock)
            {
                long before = broadcast.Released;
                while (broadcast.Released < broadcast.Count && _time.GetElapsedTime(broadcast.At(broadcast.Released).Arrived) >= broadcast.Delay)
                {
                    if (broadcast.At(broadcast.Released).Kind == Keyframe)
                        broadcast.Keyframes.Add(broadcast.Released);
                    ++broadcast.Released;
                }
                // Spectators start with the newest keyframe; the one before stays for those a little behind.
                if (broadcast.Keyframes.Count > 2)
                    broadcast.Keyframes.RemoveRange(0, broadcast.Keyframes.Count - 2);
                if (broadcast.Keyframes.Count == 2 && broadcast.Keyframes[0] > broadcast.First)
                {
                    broadcast.Records.RemoveRange(0, (int)(broadcast.Keyframes[0] - broadcast.First));
                    broadcast.First = broadcast.Keyframes[0];
                }
                if (broadcast.Released != before)
                {
                    TaskCompletionSource changed = broadcast.Changed;
                    broadcast.Changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    changed.TrySetResult();
                    if (broadcast.Ended && broadcast.Released == broadcast.Count)
                        broadcast.EndedAt = _time.GetTimestamp();
                }
                bool over = broadcast.Ended && broadcast.Released == broadcast.Count && broadcast.EndedAt != 0
                    && broadcast.Watchers.Count == 0 && _time.GetElapsedTime(broadcast.EndedAt) > KeepEnded;
                if (over)
                {
                    broadcast.Records.Clear();
                    broadcast.Keyframes.Clear();
                    _broadcasts.TryRemove(broadcast.Id, out _);
                }
            }
        }
    }

    private const int BroadcastHeader = 5;

    /// <summary>Takes one whole record off the buffer. A record of an impossible size comes back as null.</summary>
    private static bool TryTakeRecord(ref ReadOnlySequence<byte> buffer, out byte kind, out byte[]? record)
    {
        kind = 0;
        record = null;
        if (buffer.Length < BroadcastHeader)
            return false;
        Span<byte> header = stackalloc byte[BroadcastHeader];
        buffer.Slice(0, BroadcastHeader).CopyTo(header);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (size == 0 || size > MaxRecord)
            return true;
        if (buffer.Length < 4 + size)
            return false;
        kind = header[4];
        record = buffer.Slice(0, 4 + size).ToArray();
        buffer = buffer.Slice(4 + size);
        return true;
    }

    /// <summary>A frame without a snapshot: its number, a snapshot of 0 bytes, then its events.</summary>
    private static bool IsEventsOnly(byte[] record) =>
        ReadVarint(record, BroadcastHeader, out int next) >= 0 && ReadVarint(record, next, out _) == 0;

    private static long ReadVarint(byte[] data, int offset, out int next)
    {
        long value = 0;
        int shift = 0;
        next = offset;
        while (next < data.Length && shift < 63)
        {
            byte b = data[next++];
            value |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return value;
            shift += 7;
        }
        return -1;
    }

    private static byte[] MakeRecord(byte kind, params long[] values)
    {
        var body = new List<byte> { kind };
        foreach (long value in values)
        {
            ulong rest = (ulong)value;
            while (rest >= 0x80)
            {
                body.Add((byte)(rest | 0x80));
                rest >>= 7;
            }
            body.Add((byte)rest);
        }
        var record = new byte[4 + body.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)body.Count);
        body.CopyTo(record, 4);
        return record;
    }

    /// <summary>The hello that the spectators get: the game server's version and rate, the delay, and from version 2 the
    /// checksum of the data, which a spectator of other data refuses.</summary>
    private static byte[] HelloRecord((long Version, long FramesPerSecond, long DataChecksum)? server, int delaySeconds) =>
        server is { Version: >= 2 } hello
            ? MakeRecord(Hello, hello.Version, hello.FramesPerSecond, delaySeconds, hello.DataChecksum)
            : MakeRecord(Hello, FirstVersion, VersionOneFramesPerSecond, delaySeconds);
    private static byte[] WaitRecord(int seconds) => MakeRecord(Wait, seconds);
    private static byte[] EndRecord(int reason) => MakeRecord(End, reason);
}

/// <summary>Lets the broadcasts out as their delay passes.</summary>
public sealed class BroadcastPump : BackgroundService
{
    private readonly BroadcastRelay _relay;

    public BroadcastPump(BroadcastRelay relay)
    {
        _relay = relay;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A frame of the game is 33 ms; the spectators' game smooths what comes in pairs.
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            _relay.Pump();
    }
}
