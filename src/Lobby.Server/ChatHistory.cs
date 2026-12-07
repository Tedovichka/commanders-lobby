using Lobby.Contracts;

namespace Lobby.Server;

/// <summary>
/// The last messages of the open channels of the lobby (the global one, a language's, a game's), for a player who opens
/// one: a channel is not empty for whoever comes in after its talk. The lobby keeps them in memory, so a restart starts
/// them anew.
/// </summary>
public sealed class ChatHistory
{
    public const int Kept = 100;

    private readonly Dictionary<string, Queue<ChatMessage>> _channels = new();
    private readonly object _lock = new();

    public void Add(ChatMessage message)
    {
        lock (_lock)
        {
            if (!_channels.TryGetValue(message.Channel, out Queue<ChatMessage>? kept))
                _channels[message.Channel] = kept = new Queue<ChatMessage>();
            kept.Enqueue(message);
            while (kept.Count > Kept)
                kept.Dequeue();
        }
    }

    /// <summary>The messages of a channel, the oldest first.</summary>
    public IReadOnlyList<ChatMessage> Of(string channel)
    {
        lock (_lock)
            return _channels.TryGetValue(channel, out Queue<ChatMessage>? kept) ? kept.ToList() : [];
    }
}
