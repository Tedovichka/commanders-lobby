using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;
using Lobby.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

/// <summary>What the .json beside a report tells of it.</summary>
public sealed record ReportInfo(string Id, DateTimeOffset Time, Guid? UserId, string? Login, string Address, string? ClientVersion, string Note, long Size);

/// <summary>
/// The reports of problems that players send from the client with one button: a zip of the logs of the client and the
/// game, the last crash of the game and a listing of the Zero Hour folder (ReportUpload). Anybody may send one, also
/// without a sign-in, since a game that crashes may never get as far; how often is limited by ReportLimiter.
/// </summary>
public static class ReportEndpoints
{
    // The form around the zip: its boundaries, headers and the note.
    private const long FormBytes = 64 * 1024;

    public static void MapReports(this WebApplication app) => app.MapPost(LobbyRoutes.Reports, ReceiveAsync);

    private static IResult Error(int status, string code, string message) => Results.Json(new ErrorResponse(code, message), statusCode: status);

    private static IResult TooLarge() => Error(StatusCodes.Status413PayloadTooLarge, "report_too_large", "A report has 16 MB at most.");

    private static async Task<IResult> ReceiveAsync(HttpContext context, ReportStore store, ReportLimiter limiter, TimeProvider time)
    {
        // A larger body ends while it comes, not after it filled the disk of the server.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = ReportUpload.MaxBytes + FormBytes;
        if (context.Request.ContentLength > ReportUpload.MaxBytes + FormBytes)
            return TooLarge();
        bool signedIn = context.User.Identity?.IsAuthenticated == true;
        Guid? userId = signedIn ? context.User.UserId() : null;
        string address = ClientAddress.Of(context);
        if (!limiter.TryTake(userId, address))
            return Error(StatusCodes.Status429TooManyRequests, "too_many_reports", "Too many reports. Try again later.");
        if (!context.Request.HasFormContentType)
            return Error(400, "invalid_report", "A report is a zip in a form.");
        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(context.RequestAborted);
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge();
        }
        catch (Exception exception) when (exception is BadHttpRequestException or InvalidDataException or IOException)
        {
            return Error(400, "invalid_report", "A report is a zip in a form.");
        }
        IFormFile? file = form.Files.GetFile(ReportUpload.FileField);
        if (file is null || file.Length == 0)
            return Error(400, "invalid_report", "A report is a zip in a form.");
        if (file.Length > ReportUpload.MaxBytes)
            return TooLarge();
        if (!await IsZipAsync(file))
            return Error(400, "invalid_report", "A report is a zip.");
        string note = form[ReportUpload.NoteField].ToString().Trim();
        string version = context.Request.Headers[ReportUpload.VersionHeader].ToString();
        var info = new ReportInfo("", time.GetUtcNow(), userId, signedIn ? context.User.Login() : null, address,
            version.Length > 0 ? version[..Math.Min(version.Length, 100)] : null, note[..Math.Min(note.Length, ReportUpload.MaxNoteLength)], file.Length);
        string id = await store.SaveAsync(file, info, context.RequestAborted);
        return Results.Ok(new ReportResponse(id));
    }

    /// <summary>A zip starts with the header of its first file, "PK\x03\x04".</summary>
    private static async Task<bool> IsZipAsync(IFormFile file)
    {
        await using Stream stream = file.OpenReadStream();
        byte[] header = new byte[4];
        int read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false);
        return read == 4 && header is [(byte)'P', (byte)'K', 3, 4];
    }
}

/// <summary>
/// The reports on the disk: &lt;yyyyMMdd-HHmmss in UTC&gt;-&lt;login or anon&gt;-&lt;8 hex&gt;.zip, which is also the id
/// the player sees, with a .json of who sent it beside it. Over ReportOptions.MaxBytes the oldest go.
/// </summary>
public sealed class ReportStore
{
    // The note as the player wrote it, in Cyrillic too, not in \u escapes: the file is for people to read.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _folder;
    private readonly long _maxBytes;
    private readonly ILogger<ReportStore> _log;

    public ReportStore(IOptions<LobbyOptions> options, ILogger<ReportStore> log)
    {
        _folder = Path.GetFullPath(options.Value.Reports.Directory);
        _maxBytes = options.Value.Reports.MaxBytes;
        _log = log;
    }

    public string Folder => _folder;

    public async Task<string> SaveAsync(IFormFile file, ReportInfo info, CancellationToken cancel)
    {
        string id = $"{info.Time.UtcDateTime:yyyyMMdd-HHmmss}-{info.Login ?? "anon"}-{RandomNumberGenerator.GetHexString(8, lowercase: true)}";
        info = info with { Id = id };
        await _lock.WaitAsync(cancel);
        try
        {
            Directory.CreateDirectory(_folder);
            string zip = Path.Combine(_folder, id + ".zip");
            try
            {
                await using (FileStream target = new(zip, FileMode.CreateNew, FileAccess.Write))
                    await file.CopyToAsync(target, cancel);
                await File.WriteAllTextAsync(Path.Combine(_folder, id + ".json"), JsonSerializer.Serialize(info, Json), CancellationToken.None);
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException)
            {
                // Nothing half written stays.
                File.Delete(zip);
                File.Delete(Path.ChangeExtension(zip, ".json"));
                throw;
            }
            Prune(id);
        }
        finally
        {
            _lock.Release();
        }
        _log.LogInformation("Report {Id} from {Who} at {Address}, {Size} bytes", id, info.Login ?? "a player without a sign-in", info.Address, info.Size);
        return id;
    }

    /// <summary>The oldest reports go until the folder fits; never the one just sent.</summary>
    private void Prune(string newest)
    {
        var reports = Directory.EnumerateFiles(_folder)
            .Where(f => f.EndsWith(".zip", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal))
            .Select(f => new FileInfo(f))
            .GroupBy(f => Path.GetFileNameWithoutExtension(f.Name), StringComparer.Ordinal)
            .OrderBy(g => g.Min(f => f.LastWriteTimeUtc))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        long total = reports.Sum(g => g.Sum(f => f.Length));
        foreach (IGrouping<string, FileInfo> report in reports)
        {
            if (total <= _maxBytes)
                break;
            if (report.Key == newest)
                continue;
            foreach (FileInfo file in report)
            {
                try
                {
                    long size = file.Length;
                    file.Delete();
                    total -= size;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    _log.LogWarning("Could not remove the old report {File}: {Error}", file.Name, exception.Message);
                }
            }
        }
    }
}

/// <summary>
/// How often reports may come: a signed-in player 1 a minute and 20 a day, a client without a sign-in 3 an hour from
/// its address (ClientAddress), so that nobody fills the disk of the server with them.
/// </summary>
public sealed class ReportLimiter : IDisposable
{
    private enum Window
    {
        Minute,
        Day,
        AnonymousHour,
    }

    private readonly PartitionedRateLimiter<(string Who, Window Window)> _limiter;

    public ReportLimiter(IOptions<LobbyOptions> options)
    {
        ReportOptions reports = options.Value.Reports;
        _limiter = PartitionedRateLimiter.Create<(string Who, Window Window), (string Who, Window Window)>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, k => k.Window switch
            {
                Window.Minute => Rate(reports.PerMinute, TimeSpan.FromMinutes(1)),
                Window.Day => Rate(reports.PerDay, TimeSpan.FromDays(1)),
                _ => Rate(reports.AnonymousPerHour, TimeSpan.FromHours(1)),
            }));
    }

    private static FixedWindowRateLimiterOptions Rate(int permits, TimeSpan window) => new()
    {
        PermitLimit = permits,
        Window = window,
        QueueLimit = 0,
    };

    /// <summary>Takes one report of the player, or of the address without one; false when it is one too many.</summary>
    public bool TryTake(Guid? userId, string address)
    {
        var keys = userId is Guid id
            ? new[] { (id.ToString(), Window.Minute), (id.ToString(), Window.Day) }
            : new[] { (address, Window.AnonymousHour) };
        foreach ((string Who, Window Window) key in keys)
        {
            using RateLimitLease lease = _limiter.AttemptAcquire(key);
            if (!lease.IsAcquired)
                return false;
        }
        return true;
    }

    public void Dispose() => _limiter.Dispose();
}
