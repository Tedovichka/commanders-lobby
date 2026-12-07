using System.Threading.RateLimiting;
using Lobby.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace Lobby.Server;

/// <summary>
/// How often a player may call the lobby hub. Each player has buckets of calls that fill up again by themselves: one
/// for every call, and smaller ones for what costs more, as a game start, which takes a game server, a new room,
/// which goes to everybody online, and a message to everybody online. A call beyond its bucket is refused with
/// too_many_requests, so that one account cannot flood the lobby, the other players or the game servers.
/// </summary>
public sealed class HubCallLimiter : IHubFilter, IDisposable
{
    public const string Refusal = "too_many_requests: Too many requests at once. Wait a moment.";

    private enum Bucket
    {
        Calls,
        StartGame,
        CreateRoom,
        MapProgress,
        GlobalChat,
    }

    private readonly PartitionedRateLimiter<(string User, Bucket Bucket)> _limiter =
        PartitionedRateLimiter.Create<(string User, Bucket Bucket), (string User, Bucket Bucket)>(key =>
            RateLimitPartition.GetTokenBucketLimiter(key, k => OptionsOf(k.Bucket)));

    private static TokenBucketRateLimiterOptions OptionsOf(Bucket bucket) => bucket switch
    {
        // 20 calls a second, and 40 at once.
        Bucket.Calls => Rate(40, 20, TimeSpan.FromSeconds(1)),
        // A game start every 10 seconds, and a few at once for a host who tries before everybody is ready.
        Bucket.StartGame => Rate(3, 1, TimeSpan.FromSeconds(10)),
        Bucket.CreateRoom => Rate(3, 1, TimeSpan.FromSeconds(5)),
        // A download reports every 5 percent, 20 times for a map; these do not count as calls.
        Bucket.MapProgress => Rate(30, 10, TimeSpan.FromSeconds(1)),
        // A message to everybody a second, and five at once.
        _ => Rate(5, 1, TimeSpan.FromSeconds(1)),
    };

    private static TokenBucketRateLimiterOptions Rate(int burst, int tokens, TimeSpan period) => new()
    {
        TokenLimit = burst,
        TokensPerPeriod = tokens,
        ReplenishmentPeriod = period,
        QueueLimit = 0,
        AutoReplenishment = true,
    };

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocation, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        string user = invocation.Context.UserIdentifier ?? invocation.Context.ConnectionId;
        foreach (Bucket bucket in BucketsOf(invocation))
        {
            using RateLimitLease lease = _limiter.AttemptAcquire((user, bucket));
            if (!lease.IsAcquired)
                throw new HubException(Refusal);
        }
        return await next(invocation);
    }

    private static IEnumerable<Bucket> BucketsOf(HubInvocationContext invocation)
    {
        if (invocation.HubMethodName == nameof(LobbyHub.SetMapProgress))
        {
            // The end of a download is never refused: without it the player cannot be ready. Sent again, it changes nothing.
            if (invocation.HubMethodArguments is not [int percent] || percent < 100)
                yield return Bucket.MapProgress;
            yield break;
        }
        yield return Bucket.Calls;
        switch (invocation.HubMethodName)
        {
            case nameof(LobbyHub.StartGame):
                yield return Bucket.StartGame;
                break;
            case nameof(LobbyHub.CreateRoom):
                yield return Bucket.CreateRoom;
                break;
            case nameof(LobbyHub.SendChat) when invocation.HubMethodArguments is [string channel, ..] && ChatChannels.IsOpen(channel):
                yield return Bucket.GlobalChat;
                break;
        }
    }

    public void Dispose() => _limiter.Dispose();
}
