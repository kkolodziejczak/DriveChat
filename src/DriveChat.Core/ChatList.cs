using System.Text.Json.Serialization;

namespace DriveChat.Core;

[JsonConverter(typeof(JsonStringEnumConverter<ChatStatus>))]
public enum ChatStatus
{
    [JsonStringEnumMemberName("ready")] Ready,
    [JsonStringEnumMemberName("waiting for approval")] Waiting,
    [JsonStringEnumMemberName("unavailable")] Unavailable,
}

public sealed record ChatSummary(string Chat, ChatStatus Status, string? Problem, string? MyHandle, string Folder, IReadOnlyList<string> Channels);

/// <summary>All chats of this PC. Agent tools without a chat name cover every ready chat, or find the one that is meant.</summary>
public sealed class ChatList : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    public ChatList(Settings settings, Func<IdentityKey>? openKey = null)
    {
        openKey ??= Settings.OpenKey;
        var opened = new List<Chat>();
        All = opened;
        try { opened.AddRange(settings.Chats.Select(place => new Chat(settings, place, openKey()))); }
        catch
        {
            Dispose();
            throw;
        }
    }

    public IReadOnlyList<Chat> All { get; }

    public IReadOnlyList<ChatSummary> Summaries() => All.Select(c =>
    {
        try
        {
            return c.Me() is { } me ? new ChatSummary(c.Title, ChatStatus.Ready, null, me.Handle, c.Place.Folder, c.Channels())
                : new ChatSummary(c.Title, ChatStatus.Waiting, null, null, c.Place.Folder, []);
        }
        catch (Exception e) when (ChatException.IsShown(e))
        {
            return new ChatSummary(c.Title, ChatStatus.Unavailable, e.Message, null, c.Place.Folder, []);
        }
    }).ToList();

    public Chat Named(string title) => All.FirstOrDefault(c => string.Equals(c.Title, title, StringComparison.OrdinalIgnoreCase))
        ?? throw new ChatException($"There is no chat '{title}'. Chats: {string.Join(", ", All.Select(c => c.Title))}");

    public Chat At(ChatPlace place) => All.FirstOrDefault(c => c.Place == place) ?? throw new ChatException("This chat was removed.");

    /// <summary>The named chat, or the only one that has the channel.</summary>
    public Chat ForChannel(string? chat, string channel)
    {
        if (chat is not null) return Named(chat);
        var unavailable = Summaries().FirstOrDefault(s => s.Status == ChatStatus.Unavailable);
        return Ready().Where(c => c.HasChannel(channel)).ToList() switch
        {
            [_] when unavailable is not null => throw new ChatException($"{unavailable.Chat} is unavailable and may have a channel '{channel}' too. Name the chat."),
            [var only] => only,
            [] => throw new ChatException($"No chat has a channel '{channel}'. List them with the chats tool."),
            var several => throw new ChatException($"Several chats have a channel '{channel}'. Name the chat: {string.Join(", ", several.Select(c => c.Title))}"),
        };
    }

    public Chat WithMessage(Guid id) => Ready().FirstOrDefault(c => c.Read().Any(m => m.Id == id))
        ?? throw new ChatException($"Message {id} was not found.");

    /// <summary>Messages of the named chat, or of all ready ones.</summary>
    public IReadOnlyList<Message> Read(string? chat, string? channel, Func<Chat, string?, IReadOnlyList<Message>> read)
    {
        if (chat is not null) return read(Named(chat), channel);
        var chats = Ready().Where(c => channel is null || c.HasChannel(channel)).ToList();
        if (chats.Count == 0 && channel is not null) throw new ChatException($"No chat has a channel '{channel}'. List them with the chats tool.");
        return chats.SelectMany(c => read(c, channel)).OrderBy(m => m.SentAt).ThenBy(m => m.Id).ToList();
    }

    public async Task<IReadOnlyList<Message>> WaitForNew(Via reader, string? chat, string? channel, TimeSpan timeout, CancellationToken cancel = default)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            var found = Read(chat, channel, (c, ch) => c.ReadNew(reader, ch));
            var left = deadline - DateTimeOffset.UtcNow;
            if (found.Count > 0 || left <= TimeSpan.Zero) return found;
            await Task.Delay(left < PollInterval ? left : PollInterval, cancel);
        }
    }

    public IReadOnlyList<Guid> MarkRead(Via reader, IReadOnlyCollection<Guid> ids)
    {
        // Every id is checked before any is marked, so a mistake claims nothing.
        var byChat = ids.GroupBy(WithMessage).ToList();
        return byChat.SelectMany(g => g.Key.MarkRead(reader, g.ToList())).ToList();
    }

    /// <summary>Says where the owner adds one, so an agent can tell them.</summary>
    public const string NoChats = "No chat is added yet. Ask the owner to add one with + Add chat in the DriveChat window.";

    private List<Chat> Ready()
    {
        var summaries = Summaries();
        var ready = All.Where((_, i) => summaries[i].Status == ChatStatus.Ready).ToList();
        if (ready.Count > 0) return ready;
        throw new ChatException(All.Count == 0 ? NoChats : string.Join("\n",
            summaries.Select(s => s.Problem ?? $"Someone in {s.Chat} needs to approve you first.")));
    }

    public void Dispose()
    {
        foreach (var chat in All) chat.Dispose();
    }
}
