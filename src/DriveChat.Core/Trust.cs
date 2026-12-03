using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DriveChat.Core;

/// <summary>A signed claim about a key. Team is the first owner's key id, so a claim never counts in another team.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Request), "request")]
[JsonDerivedType(typeof(Vouch), "vouch")]
[JsonDerivedType(typeof(Remove), "remove")]
public abstract record Statement
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowOutOfOrderMetadataProperties = true,
        RespectNullableAnnotations = true,
    };

    public required string Team { get; init; }
    public required DateTimeOffset At { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static Statement? Parse(byte[] payload)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<Statement>(Encoding.UTF8.GetString(payload), Options);
            return parsed is null or Request { Name.Length: 0 or > 80 } || parsed is Request r && !Names.IsValid(r.Handle) ? null : parsed;
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; } // a statement without a kind
    }
}

/// <summary>Signed by the new key itself, which proves that whoever asks holds it.</summary>
/// <param name="Proof">Shows that the sender knows an invite's secret.</param>
public sealed record Request : Statement
{
    public required string Handle { get; init; }
    public required string Name { get; init; }
    public byte[]? Proof { get; init; }
}

/// <summary>A trusted person says that a request is genuine. Only an owner's vouch can make someone an owner.</summary>
public sealed record Vouch : Statement
{
    public required Guid RequestId { get; init; }
    public bool AsOwner { get; init; }
}

/// <summary>Takes a key out. Only what it signed and is listed here keeps counting, so a thief cannot backdate.</summary>
public sealed record Remove : Statement
{
    public required string Subject { get; init; }
    public required IReadOnlyList<Guid> Accepted { get; init; }
}

public sealed record SignedStatement(Guid Id, string KeyId, byte[] Key, Statement Content);

[JsonConverter(typeof(JsonStringEnumConverter<TrustLevel>))]
public enum TrustLevel
{
    [JsonStringEnumMemberName("not verified")] NotVerified,
    [JsonStringEnumMemberName("removed device")] Removed,
    [JsonStringEnumMemberName("member")] Member,
    [JsonStringEnumMemberName("owner")] Owner,
}

/// <param name="AddedBy">Handle of the person who vouched; null for the first owner and for people not verified.</param>
public sealed record Person(string KeyId, string Code, Guid RequestId, string Handle, string Name, TrustLevel Trust, string? AddedBy);

/// <summary>
/// Who counts as whom. Trust grows as a tree from the first owner: owners add owners, and any trusted person adds members.
/// It does not depend on any one person staying. The same statements give the same answer on every PC.
/// </summary>
public sealed class Trust
{
    private sealed record Node(SignedStatement Request, Node? Parent, TrustLevel Level, HashSet<Guid>? Accepted)
    {
        public string KeyId => Request.KeyId;
        public Request Asked => (Request)Request.Content;
        public bool StillCounts(Guid signedId) => Accepted is null || Accepted.Contains(signedId);
    }

    private readonly List<SignedStatement> all;
    private readonly Dictionary<Guid, SignedStatement> requests;
    private readonly Dictionary<string, Node> trusted = [];

    public Trust(string team, IEnumerable<SignedStatement> statements)
    {
        all = statements.Where(s => s.Content.Team == team).OrderBy(s => s.Content.At).ThenBy(s => s.Id).ToList();
        requests = all.Where(s => s.Content is Request).ToDictionary(s => s.Id);
        if (all.FirstOrDefault(s => s.KeyId == team && s.Content is Request) is { } first) trusted.Add(team, new Node(first, null, TrustLevel.Owner, null));
        AddOwners();
        AddMembers();
    }

    private void AddOwners()
    {
        for (var queue = new Queue<Node>(trusted.Values); queue.TryDequeue(out var owner);)
        foreach (var (_, request) in VouchesOf(owner, asOwner: true))
        {
            if (trusted.ContainsKey(request.KeyId)) continue;
            // Only the owners above can remove an owner, so two owners can never remove each other.
            var above = new HashSet<string>();
            for (var up = owner; up is not null; up = up.Parent) above.Add(up.KeyId);
            var node = new Node(request, owner, TrustLevel.Owner, RemovalOf(request.KeyId, above));
            trusted.Add(node.KeyId, node);
            queue.Enqueue(node);
        }
    }

    private void AddMembers()
    {
        var owners = trusted.Values.ToList();
        var ownerKeys = owners.Select(o => o.KeyId).ToHashSet();
        foreach (var node in Members(new HashSet<string>())) trusted.TryAdd(node.KeyId, node);

        // Two people vouched under one handle: neither counts until an owner decides.
        var disputed = trusted.Values.Where(n => n.Parent is { Level: not TrustLevel.Owner } && n.Parent.Asked.Handle != n.Asked.Handle)
            .Where(n => trusted.Values.Any(o => o.KeyId != n.KeyId && o.Asked.Handle == n.Asked.Handle && !IsSecondDevice(o)))
            .Select(n => n.KeyId).ToHashSet();
        if (disputed.Count == 0) return;
        foreach (var key in trusted.Keys.Except(ownerKeys).ToList()) trusted.Remove(key);
        foreach (var node in Members(disputed)) trusted.TryAdd(node.KeyId, node);

        static bool IsSecondDevice(Node n) => n.Parent?.Asked.Handle == n.Asked.Handle;

        Dictionary<string, Node>.ValueCollection Members(HashSet<string> excluded)
        {
            var found = new Dictionary<string, Node>();
            // Owners come first, so a member's vouch never outranks an owner's.
            for (var queue = new Queue<Node>(owners); queue.TryDequeue(out var by);)
            foreach (var (_, request) in VouchesOf(by, asOwner: false))
            {
                if (ownerKeys.Contains(request.KeyId) || found.ContainsKey(request.KeyId) || excluded.Contains(request.KeyId)) continue;
                var node = new Node(request, by, TrustLevel.Member, RemovalOf(request.KeyId, ownerKeys));
                found.Add(node.KeyId, node);
                queue.Enqueue(node);
            }
            return found.Values;
        }
    }

    private IEnumerable<(SignedStatement Vouch, SignedStatement Request)> VouchesOf(Node by, bool asOwner) =>
        all.Where(s => s.KeyId == by.KeyId && by.StillCounts(s.Id) && s.Content is Vouch v && v.AsOwner == asOwner && requests.ContainsKey(v.RequestId))
            .Select(s => (s, requests[((Vouch)s.Content).RequestId]));

    /// <summary>What the key signed that keeps counting, or null when nobody allowed to has removed it.</summary>
    private HashSet<Guid>? RemovalOf(string key, IReadOnlySet<string> allowed)
    {
        HashSet<Guid>? accepted = null;
        foreach (var s in all)
        {
            if (s.Content is not Remove remove || remove.Subject != key || !allowed.Contains(s.KeyId) || !trusted[s.KeyId].StillCounts(s.Id)) continue;
            if (accepted is null) accepted = [.. remove.Accepted];
            else accepted.IntersectWith(remove.Accepted);
        }
        return accepted;
    }

    public IReadOnlyList<Person> People => requests.Values.GroupBy(r => r.KeyId).Select(g =>
    {
        var node = trusted.GetValueOrDefault(g.Key);
        var request = node?.Request ?? g.OrderBy(r => r.Content.At).ThenBy(r => r.Id).Last(); // asking again replaces the old request
        var asked = (Request)request.Content;
        var level = node is null ? TrustLevel.NotVerified : node.Accepted is null ? node.Level : TrustLevel.Removed;
        return new Person(g.Key, IdentityKey.CodeOf(request.Key), request.Id, asked.Handle, asked.Name, level, node?.Parent?.Asked.Handle);
    }).OrderBy(p => p.Handle, StringComparer.Ordinal).ThenBy(p => p.KeyId, StringComparer.Ordinal).ToList();

    public string? NameOf(string keyId) => trusted.GetValueOrDefault(keyId)?.Asked.Name;

    public TrustLevel LevelOf(string keyId, string sender, Guid messageId) =>
        !trusted.TryGetValue(keyId, out var node) || node.Asked.Handle != sender ? TrustLevel.NotVerified
        : node.StillCounts(messageId) ? node.Level : TrustLevel.Removed;

    public bool MayRemove(string byKey, string subject)
    {
        if (!trusted.TryGetValue(byKey, out var by) || by is not { Level: TrustLevel.Owner, Accepted: null } || !trusted.TryGetValue(subject, out var node)) return false;
        if (node.Level == TrustLevel.Member) return true;
        for (var up = node.Parent; up is not null; up = up.Parent)
            if (up.KeyId == byKey) return true;
        return false;
    }

    public bool IsHandleTakenByOther(string handle, string keyId) => trusted.Values.Any(n => n.Asked.Handle == handle && n.KeyId != keyId);
}
