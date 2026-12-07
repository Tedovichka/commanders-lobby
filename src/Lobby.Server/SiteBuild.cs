using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Lobby.Server;

/// <summary>
/// The build of the web lobby that this service gives out: the script that site/app/index.html loads, as
/// /app/assets/index-&lt;hash&gt;.js. A page of another build was opened before an update of the site and has an engine
/// that the game servers may not take, so the hub sends it away (LobbyHub.OnConnectedAsync) and it loads again.
/// Null without a site, as in the tests and for a lobby whose pages come from the development server. The page
/// is read again when it changes, as when a site is put in place without starting the service again: else the
/// pages of the new site would be sent away for being new, load again, and be sent away again.
/// </summary>
public sealed partial class SiteBuild
{
    /// <summary>The header in which a page of the site names its build on each request to the service.</summary>
    public const string Header = "X-Commanders-Build";

    private readonly string? _page;
    private readonly bool _desktop;
    private readonly object _lock = new();
    private DateTime _readAt;
    private string? _current;

    public SiteBuild(IOptions<LobbyOptions> options)
    {
        _desktop = options.Value.AllowDesktopClients;
        string site = options.Value.SiteDirectory;
        if (site.Length > 0)
            _page = Path.Combine(site, "app", "index.html");
    }

    public string? Current
    {
        get
        {
            if (_page is null)
                return null;
            lock (_lock)
            {
                DateTime written = File.Exists(_page) ? File.GetLastWriteTimeUtc(_page) : DateTime.MinValue;
                if (written != _readAt)
                {
                    _readAt = written;
                    _current = written == DateTime.MinValue ? null
                        : Script().Match(File.ReadAllText(_page)) is { Success: true } match ? match.Value : null;
                }
                return _current;
            }
        }
    }

    /// <summary>Whether a client that says it runs this build may stay: always, when this service knows no build; one that
    /// names none is no page of the site, as the desktop client, and stays where AllowDesktopClients.</summary>
    public bool Takes(string? build) => Current is not string current || build == current || (string.IsNullOrEmpty(build) && _desktop);

    /// <summary>Why a client may not sign in, as the error of the service, or null when it may.</summary>
    public (string Code, string Message)? Refusal(HttpContext context)
    {
        string build = context.Request.Headers[Header].ToString();
        if (Takes(build))
            return null;
        return build.Length == 0
            ? ("desktop_retired", $"Commanders Online is played in the browser now: open https://{context.Request.Host}/app/. The desktop client is no longer supported.")
            : ("site_updated", "The site was updated while this page was open: reload the page.");
    }

    [GeneratedRegex(@"/app/assets/index-[^""']+\.js")]
    private static partial Regex Script();
}
