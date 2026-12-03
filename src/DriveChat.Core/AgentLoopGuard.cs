namespace DriveChat.Core;

/// <summary>Stops agents from answering each other without end.</summary>
public static class AgentLoopGuard
{
    public const int MaxRepliesInARow = 6;
    public const int MaxRepliesPerWindow = 6;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public static void RequireAllowed(IReadOnlyList<Message> channelMessages, string text, Guid? replyTo, DateTimeOffset now)
    {
        if (replyTo is null && Names.MentionsIn(text).Count == 0) return;

        if (AgentRepliesEndingAt(channelMessages, replyTo) >= MaxRepliesInARow)
            throw new ChatException($"Not sent: agents already replied {MaxRepliesInARow} times in a row in this thread. A person has to reply first.");

        var recent = channelMessages.Reverse().TakeWhile(m => m.Via == Via.Agent)
            .Count(m => m.SentAt > now - Window && (m.ReplyTo is not null || Names.MentionsIn(m.Text).Count > 0));
        if (recent >= MaxRepliesPerWindow)
            throw new ChatException($"Not sent: agents already replied or mentioned someone {MaxRepliesPerWindow} times here in {Window.TotalMinutes:0} minutes with no person writing. Try later or wait for a person.");
    }

    private static int AgentRepliesEndingAt(IReadOnlyList<Message> messages, Guid? id)
    {
        var byId = messages.ToDictionary(m => m.Id);
        var visited = new HashSet<Guid>();
        while (id is { } current && byId.TryGetValue(current, out var m) && m.Via == Via.Agent && visited.Add(current))
            id = m.ReplyTo;
        return visited.Count;
    }
}
