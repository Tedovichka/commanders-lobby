using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Lobby.Client.Services;

/// <summary>
/// The lobby in the game window. The game connects to this client, which renders the lobby off
/// screen and streams the pictures to it; the game sends the mouse and the keyboard back and runs
/// the matches the lobby starts. The protocol is described in LobbyFrontend.h of the game.
/// </summary>
/// <summary>Pages of the lobby that the player opens from a running match.</summary>
public enum GamePage : byte
{
    Settings = 1,
    Players = 2,
    Menu = 3,
    ChatEveryone = 4,
    ChatAllies = 5,
}

/// <summary>A player whom the paused match waits for, and the votes about him.</summary>
/// <param name="VotesNeeded">The votes to kick him: most of the players.</param>
/// <param name="WaitNeeded">The votes to wait for him: most of the players the first time, all of them after.</param>
/// <param name="Waited">How long the match waited for him in all, every time he was lost.</param>
public sealed record WaitingPlayer(int Index, int SecondsLeft, int KickVotes, int WaitVotes, int VotesNeeded, bool MyKick, bool MyWait,
    int WaitNeeded, int Waited, string Color, string Name);

/// <summary>A pause that a player asked for, or the one the players agreed to: who asked, the time, the votes.</summary>
public sealed record PauseVote(int By, string Name, int SecondsLeft, int Votes, int Needed, bool Mine);

/// <summary>
/// The players whom the paused match waits for, the pause a player asks for, and the pause the players agreed
/// to; the player may vote unless a spectator.
/// </summary>
public sealed record WaitingState(bool CanVote, IReadOnlyList<WaitingPlayer> Players, PauseVote? Request = null, PauseVote? Paused = null)
{
    /// <summary>The match stands still: for players who lost the connection, or for a pause.</summary>
    public bool IsPaused => Players.Count > 0 || Paused is not null;
}

public sealed class GameFrontend : IDisposable
{
    public const int ProtocolVersion = 1;

    /// <summary>The lobby was laid out for this size. Smaller or larger screens scale it.</summary>
    public const double DesignWidth = 1600;
    public const double DesignHeight = 900;

    private const byte ToGameFrame = 1;
    private const byte ToGameStartMatch = 2;
    private const byte ToGameQuit = 3;
    private const byte ToGameLeaveMatch = 4;
    private const byte ToGameOverlay = 5;
    private const byte ToGameSettings = 6;
    private const byte ToGameSurrender = 7;
    private const byte ToGameChat = 8;
    private const byte ToGameVote = 9;

    private const byte ToLobbyHello = 1;
    private const byte ToLobbyMouseMove = 2;
    private const byte ToLobbyMouseButton = 3;
    private const byte ToLobbyWheel = 4;
    private const byte ToLobbyKey = 5;
    private const byte ToLobbyText = 6;
    private const byte ToLobbyMatchEnded = 7;
    private const byte ToLobbyResize = 8;
    private const byte ToLobbyShowPage = 9;
    private const byte ToLobbySettings = 10;
    private const byte ToLobbyLoading = 11;
    private const byte ToLobbyWaiting = 12;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentQueue<(byte Type, byte[] Payload)> _incoming = new();
    private bool _draining;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private TopLevel? _view;
    private double _scale = 1;
    private byte[] _last = Array.Empty<byte>();
    private int _lastWidth;
    private int _lastHeight;
    private bool _needFullFrame = true;
    private bool _overlayPending;
    private Task _sending = Task.CompletedTask;
    private DispatcherTimer? _frameTimer;
    private int _quietFrames;
    private bool _frameQueued;
    private RawInputModifiers _keys;
    private RawInputModifiers _buttons;
    private char _highSurrogate;

    public GameFrontend()
    {
        _listener.Start();
    }

    /// <summary>The port the game connects to.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>The size of the game's screen in pixels.</summary>
    public PixelSize ScreenSize { get; private set; }

    /// <summary>The checksum of the data of the game, its INI files with the Community Patch; 0 when unknown.</summary>
    public uint DataChecksum { get; private set; }

    /// <summary>The server of the match rejected the data of the game: the checksum of the server's, then ours.</summary>
    public event Action<uint, uint>? DataRejected;

    /// <summary>A match runs in the game, the lobby is hidden.</summary>
    public bool InMatch { get; private set; }

    /// <summary>The match loads. The game shows the lobby meanwhile, so frames keep going to it.</summary>
    public bool Loading { get; private set; }

    /// <summary>Raised on the UI thread with how far the match loaded, in percent; 100 when it shows.</summary>
    public event Action<int>? LoadProgress;

    /// <summary>Raised on the UI thread when the game is back in the lobby after a match.</summary>
    public event Action<bool>? MatchEnded;

    /// <summary>Raised on the UI thread when the game closed: the lobby closes with it.</summary>
    public event Action? Closed;

    /// <summary>Raised on the UI thread when the game sent the settings it uses, as after a change.</summary>
    public event Action? SettingsChanged;

    /// <summary>Raised on the UI thread when the player opens a page of the lobby from the running match.</summary>
    public event Action<GamePage>? PageRequested;

    /// <summary>Raised on the UI thread when the match waits for players who lost the connection, every
    /// second while it does; null when the match goes on.</summary>
    public event Action<WaitingState?>? WaitingChanged;

    /// <summary>The player votes about a player whom the match waits for: kick him, or wait another minute.</summary>
    public void Vote(bool kick, int playerIndex) => Vote(kick ? 0 : 1, playerIndex);

    /// <summary>The player asks for a pause of a minute, or agrees to the one another player asked for.</summary>
    public void VotePause() => Vote(2, -1);

    /// <summary>The player wants to go on before the minute of the pause is over.</summary>
    public void VoteResume() => Vote(3, -1);

    private void Vote(int kind, int playerIndex)
    {
        if (InMatch && playerIndex is >= -1 and < 64)
            Send(ToGameVote, new[] { (byte)kind, unchecked((byte)(sbyte)playerIndex) });
    }

    private static PauseVote? ParsePause(string line)
    {
        string[] f = line.Split('\t');
        if (f.Length < 6 || !int.TryParse(f[0], out int by) || !int.TryParse(f[1], out int seconds) || !int.TryParse(f[2], out int votes)
            || !int.TryParse(f[3], out int needed) || !int.TryParse(f[4], out int mine))
            return null;
        return new PauseVote(by, string.Join('\t', f.Skip(5)), seconds, votes, needed, mine != 0);
    }

    private static WaitingState? ParseWaiting(byte[] payload)
    {
        string[] lines = Encoding.UTF8.GetString(payload).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2)
            return null;
        var players = new List<WaitingPlayer>();
        PauseVote? request = null;
        PauseVote? paused = null;
        foreach (string line in lines.Skip(1))
        {
            if (line.StartsWith("request=", StringComparison.Ordinal))
            {
                request = ParsePause(line["request=".Length..]);
                continue;
            }
            if (line.StartsWith("paused=", StringComparison.Ordinal))
            {
                paused = ParsePause(line["paused=".Length..]);
                continue;
            }
            string[] f = line.Split('\t');
            if (f.Length < 10 || !int.TryParse(f[0], out int index) || !int.TryParse(f[1], out int seconds) || !int.TryParse(f[2], out int kick)
                || !int.TryParse(f[3], out int wait) || !int.TryParse(f[4], out int needed) || !int.TryParse(f[5], out int mine)
                || !int.TryParse(f[6], out int waitNeeded) || !int.TryParse(f[7], out int waited))
                continue;
            players.Add(new WaitingPlayer(index, seconds, kick, wait, needed, (mine & 1) != 0, (mine & 2) != 0, waitNeeded, waited, f[8], string.Join('\t', f.Skip(9))));
        }
        return players.Count == 0 && request is null && paused is null ? null : new WaitingState(lines[0] == "vote=1", players, request, paused);
    }

    /// <summary>The settings of the game as it last sent them, by the keys of its Options.ini.</summary>
    public IReadOnlyDictionary<string, int> GameSettings { get; private set; } = new Dictionary<string, int>();

    /// <summary>The lobby covers the running match with a page the player opened.</summary>
    public bool OverlayShown { get; private set; }

    /// <summary>Shows the lobby over the match, once the game has a whole picture of the page.</summary>
    public void ShowOverlay()
    {
        OverlayShown = true;
        _overlayPending = true;
        _needFullFrame = true;
    }

    /// <summary>Gives the screen back to the match.</summary>
    public void HideOverlay()
    {
        if (!OverlayShown)
            return;
        OverlayShown = false;
        _overlayPending = false;
        Send(ToGameOverlay, new byte[] { 0 });
    }

    /// <summary>The player gives up the match, or a spectator stops watching.</summary>
    public void Surrender()
    {
        if (InMatch)
            Send(ToGameSurrender, Array.Empty<byte>());
    }

    /// <summary>Shows a chat line of the match in the game's message area.</summary>
    public void ShowChatLine(string from, string text, bool team, bool spectators)
    {
        if (!InMatch)
            return;
        byte[] line = Encoding.UTF8.GetBytes(from + "\n" + text);
        var payload = new byte[line.Length + 1];
        payload[0] = (byte)((team ? 1 : 0) | (spectators ? 2 : 0));
        line.CopyTo(payload, 1);
        Send(ToGameChat, payload);
    }

    /// <summary>The game applies the settings like its options menu and saves them.</summary>
    public void ApplySettings(IReadOnlyDictionary<string, int> settings)
    {
        GameSettings = new Dictionary<string, int>(settings);
        Send(ToGameSettings, Encoding.UTF8.GetBytes(string.Concat(settings.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Key}={p.Value}\n")))));
    }

    private static Dictionary<string, int> ParseSettings(byte[] payload)
    {
        var settings = new Dictionary<string, int>();
        foreach (string line in Encoding.UTF8.GetString(payload).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = line.IndexOf('=');
            if (equals > 0 && int.TryParse(line.AsSpan(equals + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                settings[line[..equals]] = value;
        }
        return settings;
    }

    /// <summary>Waits for the game to connect and say how large its screen is.</summary>
    public async Task<bool> AcceptAsync(TimeSpan timeout, Func<bool> gameAlive)
    {
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            Task<TcpClient> accept = _listener.AcceptTcpClientAsync(cancel.Token).AsTask();
            while (!accept.IsCompleted)
            {
                if (!gameAlive())
                    return false;
                await Task.WhenAny(accept, Task.Delay(500, cancel.Token));
            }
            _client = await accept;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        _client.NoDelay = true;
        _stream = _client.GetStream();
        (byte type, byte[] payload)? hello = await ReadMessageAsync(_stream);
        if (hello is not { type: ToLobbyHello } || hello.Value.payload.Length < 8
            || BinaryPrimitives.ReadUInt32LittleEndian(hello.Value.payload) != ProtocolVersion)
            return false;
        ScreenSize = new PixelSize(BinaryPrimitives.ReadUInt16LittleEndian(hello.Value.payload.AsSpan(4)),
            BinaryPrimitives.ReadUInt16LittleEndian(hello.Value.payload.AsSpan(6)));
        // The checksum of the data of the game, which a game of an older kit does not tell.
        if (hello.Value.payload.Length >= 12)
            DataChecksum = BinaryPrimitives.ReadUInt32LittleEndian(hello.Value.payload.AsSpan(8));
        return ScreenSize.Width > 0 && ScreenSize.Height > 0;
    }

    /// <summary>Shows the view in the game: sizes it to the screen and starts streaming pictures and taking input.</summary>
    public void Attach(TopLevel view)
    {
        _view = view;
        Resize(ScreenSize);
        // Pictures go out as the page changes: right after input, and on a timer for what moves by
        // itself, like a progress bar or new chat lines. A quiet page is looked at less often.
        _frameTimer = new DispatcherTimer(BusyFrameInterval, DispatcherPriority.Render, (_, _) => SendFrame());
        _frameTimer.Start();
        _ = Task.Run(ReadLoopAsync);
    }

    private static readonly TimeSpan BusyFrameInterval = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan QuietFrameInterval = TimeSpan.FromMilliseconds(50);
    /// <summary>Pictures without a change before the timer slows down: half a second.</summary>
    private const int QuietFramesBeforeSlowing = 30;

    /// <summary>After input: the picture of its effect goes out once the page handled it, not at the next tick.</summary>
    private void SendFrameSoon()
    {
        if (_frameQueued)
            return;
        _frameQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _frameQueued = false;
            SendFrame();
        }, DispatcherPriority.Background);
    }

    /// <summary>Asks the game to load a match with the client config the launcher wrote.</summary>
    public void StartMatch(string configPath)
    {
        InMatch = true;
        Loading = true;
        Send(ToGameStartMatch, Encoding.UTF8.GetBytes(configPath));
    }

    public void Quit() => Send(ToGameQuit, Array.Empty<byte>());

    /// <summary>Ends the match in the game at once, when its server failed.</summary>
    public void LeaveMatch()
    {
        if (InMatch)
            Send(ToGameLeaveMatch, Array.Empty<byte>());
    }

    public void Dispose()
    {
        _listener.Stop();
        _client?.Dispose();
    }

    private void Resize(PixelSize size)
    {
        if (_view is not Window window)
            return;
        ScreenSize = size;
        // The lobby keeps its layout and grows or shrinks with the screen.
        _scale = Math.Min(size.Width / DesignWidth, size.Height / DesignHeight);
        window.Width = size.Width / _scale;
        window.Height = size.Height / _scale;
        window.SetRenderScaling(_scale);
        _needFullFrame = true;
    }

    private bool _inSendFrame;

    private void SendFrame()
    {
        // Capturing runs the pending jobs of the dispatcher, which may ask for a picture again.
        if (_inSendFrame)
            return;
        _inSendFrame = true;
        try
        {
            SendFrameNow();
        }
        finally
        {
            _inSendFrame = false;
        }
    }

    private void SendFrameNow()
    {
        if (_view is null || (InMatch && !OverlayShown && !Loading) || !_sending.IsCompleted)
            return;
        WriteableBitmap? frame = _view.CaptureRenderedFrame();
        if (frame is null)
            return;
        using (frame)
        using (ILockedFramebuffer buffer = frame.Lock())
        {
            int width = buffer.Size.Width;
            int height = buffer.Size.Height;
            int rowBytes = width * 4;
            if (width != _lastWidth || height != _lastHeight)
            {
                _last = new byte[rowBytes * height];
                _lastWidth = width;
                _lastHeight = height;
                _needFullFrame = true;
            }

            // Only the rows that changed since the last picture go to the game.
            int first = -1;
            int last = -1;
            unsafe
            {
                for (int y = 0; y < height; ++y)
                {
                    var row = new ReadOnlySpan<byte>((byte*)buffer.Address + (long)y * buffer.RowBytes, rowBytes);
                    Span<byte> previous = _last.AsSpan(y * rowBytes, rowBytes);
                    if (!_needFullFrame && row.SequenceEqual(previous))
                        continue;
                    if (first < 0)
                        first = y;
                    last = y;
                    row.CopyTo(previous);
                }
            }
            _needFullFrame = false;
            if (first < 0)
            {
                // A quiet page is looked at less often.
                if (++_quietFrames == QuietFramesBeforeSlowing && _frameTimer is not null)
                    _frameTimer.Interval = QuietFrameInterval;
                return;
            }
            if (_quietFrames >= QuietFramesBeforeSlowing && _frameTimer is not null)
                _frameTimer.Interval = BusyFrameInterval;
            _quietFrames = 0;

            int rows = last - first + 1;
            var payload = new byte[12 + rows * rowBytes];
            BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)width);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), (ushort)height);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6), (ushort)first);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8), (ushort)width);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(10), (ushort)rows);
            _last.AsSpan(first * rowBytes, rows * rowBytes).CopyTo(payload.AsSpan(12));
            // Over a match the game shows the lobby only once it has the whole page.
            if (_overlayPending && first == 0 && rows == height)
            {
                _overlayPending = false;
                _sending = SendFrameAndShowAsync(payload);
            }
            else
                _sending = SendAsync(ToGameFrame, payload);
        }
    }

    private void Send(byte type, byte[] payload) => _ = SendAsync(type, payload);

    private async Task SendFrameAndShowAsync(byte[] frame)
    {
        await SendAsync(ToGameFrame, frame);
        await SendAsync(ToGameOverlay, new byte[] { 1 });
    }

    private async Task SendAsync(byte type, byte[] payload)
    {
        if (_stream is null)
            return;
        var header = new byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)(payload.Length + 1));
        header[4] = type;
        await _writeLock.WaitAsync();
        try
        {
            await _stream.WriteAsync(header);
            await _stream.WriteAsync(payload);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The game is gone, the read loop notices it.
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static async Task<(byte type, byte[] payload)?> ReadMessageAsync(NetworkStream stream)
    {
        var header = new byte[5];
        try
        {
            await stream.ReadExactlyAsync(header);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(header);
            // The list of the waiting players is the longest, a line for each of up to 32.
            if (length == 0 || length > 64 * 1024)
                return null;
            var payload = new byte[length - 1];
            await stream.ReadExactlyAsync(payload);
            return (header[4], payload);
        }
        catch (Exception exception) when (exception is IOException or EndOfStreamException or ObjectDisposedException)
        {
            return null;
        }
    }

    private async Task ReadLoopAsync()
    {
        while (_stream is not null && await ReadMessageAsync(_stream) is (byte type, byte[] payload))
        {
            _incoming.Enqueue((type, payload));
            Dispatcher.UIThread.Post(Drain);
        }
        Dispatcher.UIThread.Post(() => Closed?.Invoke());
    }

    // The headless input calls run the dispatcher's pending jobs first. One job per message would
    // then handle later messages inside earlier ones, a key before the click that focuses its text
    // box. So the messages wait in a queue that only the outermost job empties, in order.
    private void Drain()
    {
        if (_draining)
            return;
        _draining = true;
        bool input = false;
        try
        {
            while (_incoming.TryDequeue(out var message))
            {
                input |= message.Type is ToLobbyMouseMove or ToLobbyMouseButton or ToLobbyWheel or ToLobbyKey or ToLobbyText;
                Handle(message.Type, message.Payload);
            }
        }
        finally
        {
            _draining = false;
        }
        if (input)
            SendFrameSoon();
    }

    private void Handle(byte type, byte[] payload)
    {
        if (_view is null)
            return;
        switch (type)
        {
            case ToLobbyMouseMove when payload.Length >= 4:
                _view.MouseMove(PointAt(payload, 0), _keys | _buttons);
                break;
            case ToLobbyMouseButton when payload.Length >= 6:
            {
                (MouseButton button, RawInputModifiers flag) = payload[0] switch
                {
                    1 => (MouseButton.Right, RawInputModifiers.RightMouseButton),
                    2 => (MouseButton.Middle, RawInputModifiers.MiddleMouseButton),
                    _ => (MouseButton.Left, RawInputModifiers.LeftMouseButton),
                };
                Point point = PointAt(payload, 2);
                if (payload[1] != 0)
                {
                    // Like Windows, a press already counts the button as held.
                    _buttons |= flag;
                    _view.MouseDown(point, button, _keys | _buttons);
                }
                else
                {
                    _buttons &= ~flag;
                    _view.MouseUp(point, button, _keys | _buttons);
                }
                break;
            }
            case ToLobbyWheel when payload.Length >= 6:
                _view.MouseWheel(PointAt(payload, 0), new Vector(0, BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(4)) / 120.0), _keys | _buttons);
                break;
            case ToLobbyKey when payload.Length >= 4:
            {
                int modifiers = payload[3];
                _keys = ((modifiers & 1) != 0 ? RawInputModifiers.Shift : 0) | ((modifiers & 2) != 0 ? RawInputModifiers.Control : 0)
                    | ((modifiers & 4) != 0 ? RawInputModifiers.Alt : 0);
                Key key = KeyOf(BinaryPrimitives.ReadUInt16LittleEndian(payload));
                if (key == Key.None)
                    break;
                if (payload[2] != 0)
                    _view.KeyPress(key, _keys, PhysicalKey.None, null);
                else
                    _view.KeyRelease(key, _keys, PhysicalKey.None, null);
                break;
            }
            case ToLobbyText when payload.Length >= 2:
                TextInput((char)BinaryPrimitives.ReadUInt16LittleEndian(payload));
                break;
            case ToLobbySettings:
                GameSettings = ParseSettings(payload);
                SettingsChanged?.Invoke();
                break;
            case ToLobbyShowPage when payload.Length >= 1:
                if (InMatch && Enum.IsDefined((GamePage)payload[0]))
                    PageRequested?.Invoke((GamePage)payload[0]);
                break;
            case ToLobbyWaiting:
                if (InMatch)
                    WaitingChanged?.Invoke(ParseWaiting(payload));
                break;
            case ToLobbyLoading when payload.Length >= 1:
                // 100 is the end of the load: the game keeps the lobby's screen until the match shows, 101.
                Loading = InMatch && payload[0] <= 100;
                LoadProgress?.Invoke(Math.Min((int)payload[0], 101));
                break;
            case ToLobbyMatchEnded when payload.Length >= 1:
                InMatch = false;
                Loading = false;
                OverlayShown = false;
                _overlayPending = false;
                _needFullFrame = true;
                WaitingChanged?.Invoke(null);
                if (payload[0] == 2 && payload.Length >= 9)
                    DataRejected?.Invoke(BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(1)), BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(5)));
                MatchEnded?.Invoke(payload[0] == 0);
                break;
            case ToLobbyResize when payload.Length >= 4:
                Resize(new PixelSize(BinaryPrimitives.ReadUInt16LittleEndian(payload), BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(2))));
                break;
        }
    }

    private Point PointAt(byte[] payload, int offset) =>
        new(BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(offset)) / _scale, BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(offset + 2)) / _scale);

    private void TextInput(char unit)
    {
        // Enter, Backspace, Tab and the like arrive as keys.
        if (char.IsHighSurrogate(unit))
        {
            _highSurrogate = unit;
            return;
        }
        string text = char.IsLowSurrogate(unit) && _highSurrogate != '\0' ? new string(new[] { _highSurrogate, unit }) : unit.ToString();
        _highSurrogate = '\0';
        if (text.Length == 1 && (char.IsControl(text[0]) || (_keys & (RawInputModifiers.Control | RawInputModifiers.Alt)) == RawInputModifiers.Control))
            return;
        _view?.KeyTextInput(text);
    }

    /// <summary>The Avalonia key for a Windows virtual key, the ones the lobby uses.</summary>
    public static Key KeyOf(int virtualKey) => virtualKey switch
    {
        0x08 => Key.Back,
        0x09 => Key.Tab,
        0x0D => Key.Enter,
        0x10 => Key.LeftShift,
        0x11 => Key.LeftCtrl,
        0x12 => Key.LeftAlt,
        0x1B => Key.Escape,
        0x20 => Key.Space,
        0x21 => Key.PageUp,
        0x22 => Key.PageDown,
        0x23 => Key.End,
        0x24 => Key.Home,
        0x25 => Key.Left,
        0x26 => Key.Up,
        0x27 => Key.Right,
        0x28 => Key.Down,
        0x2D => Key.Insert,
        0x2E => Key.Delete,
        >= 0x30 and <= 0x39 => Key.D0 + (virtualKey - 0x30),
        >= 0x41 and <= 0x5A => Key.A + (virtualKey - 0x41),
        >= 0x70 and <= 0x7B => Key.F1 + (virtualKey - 0x70),
        _ => Key.None,
    };
}
