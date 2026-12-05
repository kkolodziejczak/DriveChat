using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DriveChat.Core;

/// <summary>A signed claim about a key. Team is part of it, so a claim never counts in another chat.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(JoinRequest), "request")]
[JsonDerivedType(typeof(Approval), "approval")]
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
            return parsed is JoinRequest r && Names.ProblemWithPersonName(r.Name) is not null ? null : parsed;
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; } // a statement without a kind
    }
}

/// <summary>Signed by the new key itself, which proves that whoever asks holds it.</summary>
public sealed record JoinRequest : Statement
{
    public required string Name { get; init; }
    [JsonIgnore] public string Handle => Names.HandleOf(Name);
}

/// <summary>Signed by an approved person: this request is genuine.</summary>
public sealed record Approval : Statement { public required Guid RequestId { get; init; } }

public sealed record SignedStatement(Guid Id, string KeyId, Statement Content);

public sealed record Person(Guid RequestId, string KeyId, string Handle, string Name, bool IsApproved, string? ApprovedBy);

/// <summary>
/// Who counts as whom: the founder, and everyone whom an approved person approved.
/// A name belongs to the first key this PC saw approved for it, so nobody can take over a name that is in use.
/// </summary>
public sealed class Trust
{
    /// <param name="At">When the approval was made; null for the founder.</param>
    private sealed record Approved(JoinRequest Request, Guid RequestId, string? By, DateTimeOffset? At);

    private readonly Dictionary<Guid, SignedStatement> requests = [];
    private readonly Dictionary<string, Approved> approved = [];

    /// <param name="inOrderReceived">This team's statements, which must stay in the order in which this PC received them.</param>
    public Trust(string team, IEnumerable<SignedStatement> inOrderReceived)
    {
        var founder = TeamId.FounderOf(team);
        var approvals = new List<SignedStatement>();
        foreach (var s in inOrderReceived)
        {
            if (s.Content is JoinRequest request)
            {
                requests.Add(s.Id, s);
                if (s.KeyId == founder) approved.TryAdd(founder, new Approved(request, s.Id, null, null));
                else FollowNewerName(s, request);
            }
            else approvals.Add(s);

            // An approval can arrive before its request or its signer's approval, and counts only from when those are there.
            while (approvals.RemoveAll(TryApply) > 0) { }
        }
    }

    /// <summary>
    /// The person's latest request made before the approval counts, so a name changed while the approval was on its way wins.
    /// A later request changes nothing: messages already sent under the approved name must keep counting.
    /// </summary>
    private bool TryApply(SignedStatement s)
    {
        if (s.Content is not Approval approval || !approved.TryGetValue(s.KeyId, out var by)
            || !requests.TryGetValue(approval.RequestId, out var request) || approved.ContainsKey(request.KeyId)) return false;
        var latest = requests.Values.Where(r => r.KeyId == request.KeyId && r.Content.At <= approval.At).Prepend(request).MaxBy(r => r.Content.At)!;
        var asked = (JoinRequest)latest.Content;
        if (IsTaken(asked.Handle)) return false;
        approved.Add(request.KeyId, new Approved(asked, latest.Id, by.Request.Handle, approval.At));
        return true;
    }

    /// <summary>A request from before the approval that arrives after it.</summary>
    private void FollowNewerName(SignedStatement s, JoinRequest request)
    {
        if (approved.TryGetValue(s.KeyId, out var a) && a.At is { } at && request.At <= at && request.At > a.Request.At
            && !approved.Any(other => other.Key != s.KeyId && Names.LookOf(other.Value.Request.Handle) == Names.LookOf(request.Handle)))
            approved[s.KeyId] = a with { Request = request, RequestId = s.Id };
    }

    /// <summary>Also when an approved name only looks the same, such as BILL and BIII.</summary>
    public bool IsTaken(string handle) => approved.Values.Any(a => Names.LookOf(a.Request.Handle) == Names.LookOf(handle));

    /// <summary>True when this key, or a PC without a key, cannot join as that person. An approved key keeps its name.</summary>
    public bool IsTakenFor(string? keyId, string handle) => !(keyId is not null && approved.ContainsKey(keyId)) && IsTaken(handle);

    /// <summary>
    /// Other keys that wait under this name, or one that looks the same. A new key asking for it is refused: it is usually the
    /// same person on another PC, who should use their key file instead of becoming a rival for their own name.
    /// </summary>
    public IEnumerable<Person> OthersAsking(string? keyId, string handle) =>
        People.Where(p => !p.IsApproved && p.KeyId != keyId && Names.LookOf(p.Handle) == Names.LookOf(handle));

    /// <summary>One entry per key: its approved request, or else the latest one.</summary>
    public IReadOnlyList<Person> People => requests.Values.GroupBy(r => r.KeyId).Select(g =>
    {
        if (approved.TryGetValue(g.Key, out var a)) return new Person(a.RequestId, g.Key, a.Request.Handle, a.Request.Name, true, a.By);
        var latest = g.OrderBy(r => r.Content.At).Last();
        var asked = (JoinRequest)latest.Content;
        return new Person(latest.Id, g.Key, asked.Handle, asked.Name, false, null);
    }).OrderBy(p => p.Handle, StringComparer.Ordinal).ThenBy(p => p.KeyId, StringComparer.Ordinal).ToList();

    public (string Handle, string Name)? ApprovedAs(string keyId) =>
        approved.TryGetValue(keyId, out var a) ? (a.Request.Handle, a.Request.Name) : null;
}
