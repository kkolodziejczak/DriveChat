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
            return parsed is JoinRequest r && !(Names.IsValid(r.Handle) && Names.IsPersonName(r.Name)) ? null : parsed;
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; } // a statement without a kind
    }
}

/// <summary>Signed by the new key itself, which proves that whoever asks holds it.</summary>
public sealed record JoinRequest : Statement
{
    public required string Handle { get; init; }
    public required string Name { get; init; }
}

/// <summary>Signed by an approved person: this request is genuine.</summary>
public sealed record Approval : Statement { public required Guid RequestId { get; init; } }

public sealed record SignedStatement(Guid Id, string KeyId, Statement Content);

public sealed record Person(Guid RequestId, string KeyId, string Handle, string Name, bool IsApproved, string? ApprovedBy);

/// <summary>
/// Who counts as whom: the founder, and everyone whom an approved person approved.
/// A handle belongs to the first key this PC saw approved for it, so nobody can take over a handle that is in use.
/// </summary>
public sealed class Trust
{
    private sealed record Approved(JoinRequest Request, Guid RequestId, string? By);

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
                if (s.KeyId == founder) approved.TryAdd(founder, new Approved(request, s.Id, null));
            }
            else approvals.Add(s);

            // An approval can arrive before its request or its signer's approval, and counts only from when those are there.
            while (approvals.RemoveAll(TryApply) > 0) { }
        }
    }

    private bool TryApply(SignedStatement s)
    {
        if (s.Content is not Approval approval || !approved.TryGetValue(s.KeyId, out var by)
            || !requests.TryGetValue(approval.RequestId, out var request) || approved.ContainsKey(request.KeyId)) return false;
        var asked = (JoinRequest)request.Content;
        if (!IsHandleFreeFor(asked.Handle, by.Request.Handle)) return false;
        approved.Add(request.KeyId, new Approved(asked, request.Id, by.Request.Handle));
        return true;
    }

    /// <summary>A handle in use can only be extended by its own holder, for another PC.</summary>
    public bool IsHandleFreeFor(string handle, string approverHandle) =>
        handle == approverHandle || approved.Values.All(a => a.Request.Handle != handle);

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
