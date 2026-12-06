using System.Text.Json.Serialization;

namespace DriveChat.Core;

[JsonConverter(typeof(JsonStringEnumConverter<ChatStatus>))]
public enum ChatStatus
{
    [JsonStringEnumMemberName("ready")] Ready,
    [JsonStringEnumMemberName("waiting for approval")] Waiting,
    [JsonStringEnumMemberName("unavailable")] Unavailable,
}

public sealed record ChatSummary(string Id, string Chat, ChatStatus Status, string? Problem, string? MyHandle, string Folder, IReadOnlyList<string> Channels);

/// <summary>All chats of this PC. Agent tools without a chat id cover every ready chat, or find the one that is meant.</summary>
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
            return c.Me() is { } me ? new ChatSummary(c.Id, c.Title, ChatStatus.Ready, null, me.Handle, c.Place.Folder, c.Channels())
                : new ChatSummary(c.Id, c.Title, ChatStatus.Waiting, null, null, c.Place.Folder, []);
        }
        catch (Exception e) when (ChatException.IsShown(e))
        {
            return new ChatSummary(c.Id, c.Title, ChatStatus.Unavailable, e.Message, null, c.Place.Folder, []);
        }
    }).ToList();

    /// <summary>By id, not title: titles are numbered by position, so a remembered one can come to mean another chat.</summary>
    public Chat WithId(string id) => All.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? throw new ChatException(All.Count == 0 ? NoChats : $"There is no chat with the id '{id}'. Chats: {Listed(All)}");

    /// <summary>The chat with this id, or the only one.</summary>
    public Chat One(string? id) => id is not null ? WithId(id) : All switch
    {
        [var only] => only,
        [] => throw new ChatException(NoChats),
        _ => throw new ChatException($"Name the chat by its id: {Listed(All)}"),
    };

    public Chat At(ChatPlace place) => All.FirstOrDefault(c => c.Place == place) ?? throw new ChatException("This chat was removed.");

    /// <summary>The chat with this id, or the only one that has the channel.</summary>
    public Chat ForChannel(string? chatId, string channel)
    {
        if (chatId is not null) return WithId(chatId);
        // One look at the chats: a chat that turns unavailable after it still counts with the channels it had.
        var summaries = Summaries();
        var unavailable = summaries.FirstOrDefault(s => s.Status == ChatStatus.Unavailable);
        var listed = summaries.Where(s => s.Channels.Contains(channel)).Select(s => s.Id).ToHashSet();
        return Ready(summaries).Where(c => listed.Contains(c.Id) || c.HasChannel(channel)).ToList() switch
        {
            [_] when unavailable is not null => throw new ChatException($"{unavailable.Chat} is unavailable and may have a channel '{channel}' too. Name the chat by its id."),
            [var only] => only,
            [] => throw new ChatException($"No chat has a channel '{channel}'. List them with the chats tool."),
            var several => throw new ChatException($"Several chats have a channel '{channel}'. Name the chat by its id: {Listed(several)}"),
        };
    }

    private static string Listed(IEnumerable<Chat> chats) => string.Join(", ", chats.Select(c => $"{c.Id} ({c.Title})"));

    public Chat WithMessage(Guid id) => Ready().FirstOrDefault(c => c.Read().Any(m => m.Id == id))
        ?? throw new ChatException($"Message {id} was not found.");

    /// <summary>Messages of the chat with this id, or of all ready ones.</summary>
    public IReadOnlyList<Message> Read(string? chat, string? channel, Func<Chat, string?, IReadOnlyList<Message>> read)
    {
        if (chat is not null) return read(WithId(chat), channel);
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
        // Every id is checked before any is marked, so a mistake claims nothing. Each chat has its own database, so a chat
        // that fails to mark gives back what the others marked; only a crash in between leaves those marked.
        var byChat = ids.GroupBy(WithMessage).ToList();
        var marked = new List<(Chat Chat, IReadOnlyList<Guid> Ids)>();
        try
        {
            foreach (var group in byChat) marked.Add((group.Key, group.Key.MarkRead(reader, group.ToList())));
        }
        catch
        {
            foreach (var (chat, won) in marked)
            {
                try { chat.Unmark(reader, won); }
                catch (Exception e) when (ChatException.IsShown(e)) { } // the first failure is the one to report
            }
            throw;
        }
        return marked.SelectMany(m => m.Ids).ToList();
    }

    /// <summary>Says where the owner adds one, so an agent can tell them.</summary>
    public const string NoChats = "No chat is added yet. Ask the owner to add one with + Add chat in the DriveChat window.";

    private List<Chat> Ready(IReadOnlyList<ChatSummary>? summaries = null)
    {
        summaries ??= Summaries();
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
