using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Konscious.Security.Cryptography;
using Lobby.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

/// <summary>
/// The slots of a lobby service for hashing passwords (PasswordHasher). Each hash takes 19 MiB and a processor for a while:
/// only a few at once, so that a burst of logins cannot take the memory of a small server. A request that finds no free
/// slot within a while is told to try again. One set for each service, not for the process: the lobbies of the tests, many
/// in one process at once, each have their own, as a real service has; with one set for all, their sign-ups waited past
/// the while and failed tests now and then.
/// </summary>
public sealed class PasswordSlots
{
    public const int HashesAtOnce = 4;
    private static readonly TimeSpan SlotWait = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim _slots = new(HashesAtOnce, HashesAtOnce);

    /// <summary>The slots free now.</summary>
    public int Free => _slots.CurrentCount;

    /// <summary>A slot until the lease goes; null when none came free in time.</summary>
    public async Task<IDisposable?> TryTakeAsync()
    {
        if (!await _slots.WaitAsync(SlotWait))
            return null;
        return new Lease(_slots);
    }

    /// <summary>Hash in one of the slots; null when none came free in time.</summary>
    public async Task<string?> TryHashAsync(string password)
    {
        using IDisposable? lease = await TryTakeAsync();
        return lease is null ? null : PasswordHasher.Hash(password);
    }

    /// <summary>Verify in one of the slots; null when none came free in time.</summary>
    public async Task<bool?> TryVerifyAsync(string password, string stored)
    {
        using IDisposable? lease = await TryTakeAsync();
        return lease is null ? null : PasswordHasher.Verify(password, stored);
    }

    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                slots.Release();
        }
    }
}

/// <summary>Argon2id with the OWASP minimum parameters: 19 MiB, 2 passes, 1 lane.</summary>
public static class PasswordHasher
{
    private const int MemoryKib = 19456;
    private const int Iterations = 2;
    private const int Lanes = 1;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;


    public static string Hash(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Compute(password, salt, MemoryKib, Iterations, Lanes, HashBytes);
        return $"argon2id$m={MemoryKib},t={Iterations},p={Lanes}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        string[] parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "argon2id")
            return false;
        int memory = 0, iterations = 0, lanes = 0;
        foreach (string pair in parts[1].Split(','))
        {
            string[] kv = pair.Split('=');
            if (kv.Length != 2 || !int.TryParse(kv[1], out int value))
                return false;
            switch (kv[0])
            {
                case "m": memory = value; break;
                case "t": iterations = value; break;
                case "p": lanes = value; break;
            }
        }
        byte[] salt = Convert.FromBase64String(parts[2]);
        byte[] expected = Convert.FromBase64String(parts[3]);
        byte[] actual = Compute(password, salt, memory, iterations, lanes, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static byte[] Compute(string password, byte[] salt, int memory, int iterations, int lanes, int length)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memory,
            Iterations = iterations,
            DegreeOfParallelism = lanes,
        };
        return argon.GetBytes(length);
    }
}

public static partial class AccountRules
{
    [GeneratedRegex("^[A-Za-z0-9_-]{3,16}$")]
    private static partial Regex LoginPattern();

    /// <summary>Logins become player names in the game, which forbids separators like ',' ':' ';'.</summary>
    public static bool IsValidLogin(string? login) => login is not null && LoginPattern().IsMatch(login);

    public static bool IsValidPassword(string? password) => password is not null && password.Length >= 8 && password.Length <= 128;
}

/// <summary>
/// Wrong passwords, counted in memory: for each login from each client address, so that nobody locks a player out of
/// his account from elsewhere, and for each address over all logins. A login with MaxFailedLogins wrong passwords
/// from one address, or an address with MaxFailedLoginsPerAddress, waits LockoutMinutes. Logins that do not exist
/// count the same, so the lock tells nobody which accounts there are.
/// </summary>
public sealed class LoginAttempts
{
    private sealed class Count
    {
        public int Failures;
        public DateTime Last;
        public DateTime LockedUntil;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, Count> _counts = new();
    private readonly LobbyOptions _options;
    private DateTime _pruned;

    public LoginAttempts(IOptions<LobbyOptions> options)
    {
        _options = options.Value;
    }

    private TimeSpan Window => TimeSpan.FromMinutes(_options.LockoutMinutes);

    // A login has no line break, so the two kinds of keys never meet.
    private static string OfLogin(string login, string address) => login + "\n" + address;

    private static string OfAddress(string address) => "\n" + address;

    public bool IsLocked(string login, string address, DateTime now)
    {
        lock (_lock)
            return IsLocked(OfLogin(login, address), now) || IsLocked(OfAddress(address), now);
    }

    private bool IsLocked(string key, DateTime now) => _counts.TryGetValue(key, out Count? count) && count.LockedUntil > now;

    public void Failed(string login, string address, DateTime now)
    {
        lock (_lock)
        {
            Add(OfLogin(login, address), _options.MaxFailedLogins, now);
            Add(OfAddress(address), _options.MaxFailedLoginsPerAddress, now);
            // Counts that are over go now and then.
            if (now - _pruned > Window)
            {
                _pruned = now;
                foreach (string key in _counts.Where(c => now - c.Value.Last > Window && c.Value.LockedUntil <= now).Select(c => c.Key).ToList())
                    _counts.Remove(key);
            }
        }
    }

    /// <summary>The right password: the login starts anew from this address. The count of the address goes on, so that
    /// logins to an account of one's own do not open the way to guess those of others.</summary>
    public void Succeeded(string login, string address)
    {
        lock (_lock)
            _counts.Remove(OfLogin(login, address));
    }

    private void Add(string key, int limit, DateTime now)
    {
        // Wrong passwords long ago count no more.
        if (!_counts.TryGetValue(key, out Count? count) || now - count.Last > Window)
            _counts[key] = count = new Count();
        count.Last = now;
        if (++count.Failures >= limit)
        {
            count.LockedUntil = now + Window;
            count.Failures = 0;
        }
    }
}

public sealed class SessionService
{
    private readonly LobbyDb _db;
    private readonly LobbyOptions _options;
    private readonly TimeProvider _time;

    public SessionService(LobbyDb db, IOptions<LobbyOptions> options, TimeProvider time)
    {
        _db = db;
        _options = options.Value;
        _time = time;
    }

    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public async Task<AuthResponse> CreateAsync(UserAccount user, bool remember)
    {
        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        DateTime now = _time.GetUtcNow().UtcDateTime;
        DateTime expires = now.AddDays(remember ? _options.SessionDays : 1);
        // The sessions of the account that ran out go: nothing reads them again, and each sign-in would add one for good.
        await _db.Sessions.Where(s => s.UserId == user.Id && s.ExpiresAt <= now).ExecuteDeleteAsync();
        _db.Sessions.Add(new SessionRecord { Id = Guid.NewGuid(), UserId = user.Id, TokenHash = HashToken(token), CreatedAt = now, ExpiresAt = expires });
        await _db.SaveChangesAsync();
        return new AuthResponse(token, new DateTimeOffset(expires, TimeSpan.Zero), user.ToProfile());
    }

    public async Task<UserAccount?> FindUserAsync(string token)
    {
        string hash = HashToken(token);
        SessionRecord? session = await _db.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.TokenHash == hash);
        if (session is null || session.ExpiresAt <= _time.GetUtcNow().UtcDateTime)
            return null;
        return await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == session.UserId);
    }

    public async Task RevokeAsync(string token)
    {
        string hash = HashToken(token);
        await _db.Sessions.Where(s => s.TokenHash == hash).ExecuteDeleteAsync();
    }
}

/// <summary>"Authorization: Bearer token", or ?access_token= for the hub's WebSocket, as SignalR sends it.</summary>
public sealed class SessionAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "Session";

    public SessionAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    public static string? ReadToken(HttpRequest request)
    {
        string header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.Ordinal))
            return header["Bearer ".Length..].Trim();
        if (request.Path.StartsWithSegments(LobbyRoutes.Hub) && request.Query.TryGetValue("access_token", out var query))
            return query.ToString();
        return null;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? token = ReadToken(Request);
        if (string.IsNullOrEmpty(token))
            return AuthenticateResult.NoResult();
        SessionService sessions = Context.RequestServices.GetRequiredService<SessionService>();
        UserAccount? user = await sessions.FindUserAsync(token);
        if (user is null)
            return AuthenticateResult.Fail("Unknown or expired session");
        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Login),
        }, SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}

public static class ClaimsExtensions
{
    public static Guid UserId(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static string Login(this ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Name)!;
}

public static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    public static void MapAuth(this WebApplication app)
    {
        app.MapPost(LobbyRoutes.Register, RegisterAsync).RequireRateLimiting(RateLimitPolicy);
        app.MapPost(LobbyRoutes.Login, LoginAsync).RequireRateLimiting(RateLimitPolicy);
        app.MapPost(LobbyRoutes.Logout, LogoutAsync).RequireAuthorization();
        app.MapGet(LobbyRoutes.Me, MeAsync).RequireAuthorization();
    }

    private static IResult Error(int status, string code, string message) => Results.Json(new ErrorResponse(code, message), statusCode: status);

    /// <summary>All slots for passwords are busy (PasswordSlots): the client tries again a moment later.</summary>
    private static IResult Busy() => Error(StatusCodes.Status429TooManyRequests, "too_many_requests", "The server is busy. Try again in a moment.");

    /// <summary>A client of an old build or of none that may not sign in (SiteBuild), as the answer to give it.</summary>
    private static IResult? Refused(HttpContext context, SiteBuild site) =>
        site.Refusal(context) is var (code, message) ? Error(StatusCodes.Status426UpgradeRequired, code, message) : null;

    private static async Task<IResult> RegisterAsync(RegisterRequest request, HttpContext context, SiteBuild site, LobbyDb db, SessionService sessions,
        IOptions<LobbyOptions> options, TimeProvider time, PasswordSlots passwords)
    {
        if (Refused(context, site) is IResult refused)
            return refused;
        if (!AccountRules.IsValidLogin(request.Login))
            return Error(400, "invalid_login", "A login has 3 to 16 letters, digits, '_' or '-'.");
        if (!AccountRules.IsValidPassword(request.Password))
            return Error(400, "invalid_password", "A password has 8 to 128 characters.");
        string key = request.Login.ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.LoginKey == key))
            return Error(409, "login_taken", "This login is taken.");

        if (await passwords.TryHashAsync(request.Password) is not string hash)
            return Busy();
        var user = new UserAccount
        {
            Id = Guid.NewGuid(),
            Login = request.Login,
            LoginKey = key,
            PasswordHash = hash,
            CreatedAt = time.GetUtcNow().UtcDateTime,
            Rating = options.Value.StartingRating,
        };
        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            return Error(409, "login_taken", "This login is taken.");
        }
        return Results.Ok(await sessions.CreateAsync(user, remember: true));
    }

    private static async Task<IResult> LoginAsync(LoginRequest request, HttpContext context, SiteBuild site, LobbyDb db, SessionService sessions,
        LoginAttempts attempts, TimeProvider time, PasswordSlots passwords)
    {
        if (Refused(context, site) is IResult refused)
            return refused;
        const string wrong = "Wrong login or password.";
        // No account has another login, and so no count of wrong passwords for it.
        if (!AccountRules.IsValidLogin(request.Login) || string.IsNullOrEmpty(request.Password))
            return Error(401, "wrong_credentials", wrong);
        string key = request.Login.ToLowerInvariant();
        string address = ClientAddress.Of(context);
        DateTime now = time.GetUtcNow().UtcDateTime;
        // Before the account is looked up: the answer is the same whether it exists or not.
        if (attempts.IsLocked(key, address, now))
            return Error(423, "locked", "Too many wrong passwords. Try again in a few minutes.");
        UserAccount? user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.LoginKey == key);
        // A login that does not exist is hashed too, so the response time does not tell which logins exist.
        bool? right = await passwords.TryVerifyAsync(request.Password, user?.PasswordHash ?? DummyHash.Value);
        if (right is null)
            return Busy();
        if (user is null || right == false)
        {
            attempts.Failed(key, address, now);
            return Error(401, "wrong_credentials", wrong);
        }
        attempts.Succeeded(key, address);
        return Results.Ok(await sessions.CreateAsync(user, request.Remember));
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, SessionService sessions)
    {
        string? token = SessionAuthenticationHandler.ReadToken(context.Request);
        if (token is not null)
            await sessions.RevokeAsync(token);
        return Results.NoContent();
    }

    private static async Task<IResult> MeAsync(ClaimsPrincipal principal, LobbyDb db)
    {
        UserAccount? user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == principal.UserId());
        return user is null ? Results.Unauthorized() : Results.Ok(user.ToProfile());
    }

    private static readonly Lazy<string> DummyHash = new(() => PasswordHasher.Hash("not a real password"));
}
