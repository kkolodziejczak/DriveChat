namespace DriveChat.Core;

/// <summary>A post as it reads now, after its edits. Deleted posts have no Message.</summary>
/// <param name="Trust">Who signed it. Agents never receive messages that are not verified or from a removed device.</param>
/// <param name="IsMine">Signed by this PC's key, or by another verified key of the same person.</param>
public sealed record Message(
    Guid Id, string Channel, string Sender, string SenderName, Via Via, DateTimeOffset SentAt,
    string Text, Guid? ReplyTo, Via? EditedVia, TrustLevel Trust, bool IsMine)
{
    public bool IsTrusted => Trust >= TrustLevel.Member;

    public bool Mentions(string handle) => Names.MentionsIn(Text).Contains(handle);
}

public static class Timeline
{
    /// <summary>The same events give the same result on every PC, whatever order they arrived in.</summary>
    public static IReadOnlyList<Message> Build(IEnumerable<SignedEvent> events, Trust trust, string myKeyId, string myHandle)
    {
        var all = events.OrderBy(e => e.Content.SentAt).ThenBy(e => e.Id).ToList();
        var levels = all.ToDictionary(e => e.Id, e => trust.LevelOf(e.KeyId, e.Content.Sender, e.Id));
        var posts = all.Where(e => e.Content is Post).ToDictionary(e => e.Id);
        var deleted = new HashSet<Guid>();
        var edits = new Dictionary<Guid, Edit>();

        foreach (var e in all)
        {
            if (e.Content is Delete delete && BySamePerson(e, delete.Target)) deleted.Add(delete.Target);
            if (e.Content is Edit edit && BySamePerson(e, edit.Target)) edits[edit.Target] = edit;
        }

        return posts.Values.Where(p => !deleted.Contains(p.Id)).Select(p =>
        {
            var post = (Post)p.Content;
            var edit = edits.GetValueOrDefault(p.Id);
            var level = levels[p.Id];
            var name = IsTrusted(p.Id) ? trust.NameOf(p.KeyId)! : post.SenderName;
            var isMine = p.KeyId == myKeyId || IsTrusted(p.Id) && post.Sender == myHandle && trust.LevelOf(myKeyId, myHandle, p.Id) is var mine && mine != TrustLevel.NotVerified;
            return new Message(p.Id, post.Channel, post.Sender, name, post.Via, post.SentAt,
                edit?.Text ?? post.Text, post.ReplyTo, edit?.Via, level, isMine);
        }).ToList();

        bool IsTrusted(Guid id) => levels[id] >= TrustLevel.Member;

        // A removed device changes nothing more, not even its own messages.
        bool BySamePerson(SignedEvent change, Guid target) => levels[change.Id] != TrustLevel.Removed
            && posts.TryGetValue(target, out var post) && post.Content.Channel == change.Content.Channel
            && (post.KeyId == change.KeyId || IsTrusted(change.Id) && IsTrusted(post.Id) && post.Content.Sender == change.Content.Sender);
    }
}
