namespace DriveChat.Core;

/// <summary>A post as it reads now, after its edits. Posts by people not approved have no Message.</summary>
public sealed record Message(
    Guid Id, string Chat, string ChatId, string Channel, string Sender, string SenderName, Via Via, DateTimeOffset SentAt,
    string Text, Guid? ReplyTo, Via? EditedVia)
{
    /// <summary>After this, what was said stays said.</summary>
    public static readonly TimeSpan EditWindow = TimeSpan.FromMinutes(2);

    public bool CanBeEditedAt(DateTimeOffset now) => now - SentAt <= EditWindow;

    public bool Mentions(string handle) => Names.MentionsIn(Text).Contains(handle);
}

public static class Timeline
{
    public static IReadOnlyList<Message> Build(string chat, string chatId, IEnumerable<SignedEvent> events, Trust trust)
    {
        var all = events.Where(e => trust.ApprovedAs(e.KeyId)?.Handle == e.Content.Sender)
            .OrderBy(e => e.Content.SentAt).ThenBy(e => e.Id).ToList();
        var posts = all.Where(e => e.Content is Post).ToDictionary(e => e.Id);
        var edits = new Dictionary<Guid, Edit>();

        foreach (var e in all)
            if (e.Content is Edit edit && InTimeBySamePerson(e, edit) && !AgentAddsMention(edit)) edits[edit.Target] = edit;

        return all.Where(e => e.Content is Post).Select(e =>
        {
            var post = (Post)e.Content;
            var edit = edits.GetValueOrDefault(e.Id);
            return new Message(e.Id, chat, chatId, post.Channel, post.Sender, trust.ApprovedAs(e.KeyId)!.Value.Name, post.Via, post.SentAt,
                edit?.Text ?? post.Text, post.ReplyTo, edit?.Via);
        }).ToList();

        bool InTimeBySamePerson(SignedEvent change, Edit edit) => posts.TryGetValue(edit.Target, out var post)
            && post.Content.Channel == edit.Channel && post.Content.Sender == edit.Sender && edit.SentAt - post.Content.SentAt <= Message.EditWindow;

        // Checked here too, against the text the edit replaces once everything has synced: an agent on a PC that had not
        // received the owner's correction yet could otherwise bring back a mention the owner removed.
        bool AgentAddsMention(Edit edit) => edit.Via == Via.Agent
            && !Names.MentionsIn(edit.Text).IsSubsetOf(Names.MentionsIn(edits.GetValueOrDefault(edit.Target)?.Text ?? ((Post)posts[edit.Target].Content).Text));
    }
}
