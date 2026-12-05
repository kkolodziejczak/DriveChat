using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DriveChat.Core;

/// <summary>
/// A signed payload as it lies in the shared folder. Its id is a hash of the payload and key, so nobody can put
/// different content under an id that others already know or refer to.
/// </summary>
public sealed class SignedFile
{
    private sealed record Wire(byte[] Payload, byte[] Key, byte[] Signature);

    private SignedFile(byte[] payload, byte[] key, byte[] signature)
    {
        (Payload, Key, Signature) = (payload, key, signature);
        Id = new Guid(SHA256.HashData([.. SHA256.HashData(payload), .. key]).AsSpan(0, 16));
        KeyId = IdentityKey.IdOf(key);
    }

    public Guid Id { get; }
    public byte[] Payload { get; }
    public byte[] Key { get; }
    public string KeyId { get; }
    private byte[] Signature { get; }

    public static SignedFile Sign(IdentityKey key, string payload)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        return new SignedFile(bytes, key.PublicKey, key.Sign(bytes));
    }

    public string ToJson() => JsonSerializer.Serialize(new Wire(Payload, Key, Signature), JsonSerializerOptions.Web);

    /// <summary>Null when the content is broken, was changed, or lies under another file's id.</summary>
    public static SignedFile? Verify(string json, Guid expectedId) =>
        ParseOwnCache(json) is { } file && file.Id == expectedId && file.HasValidSignature() ? file : null;

    /// <summary>For a file that is replaced, such as a receipt, whose name is not its id.</summary>
    public static SignedFile? VerifyReplaceable(string json) => ParseOwnCache(json) is { } file && file.HasValidSignature() ? file : null;

    /// <summary>For content that <see cref="Verify"/> accepted before it was cached on this PC.</summary>
    public static SignedFile? ParseOwnCache(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Wire>(json, JsonSerializerOptions.Web) is { Payload: not null, Key: not null, Signature: not null } wire
                ? new SignedFile(wire.Payload, wire.Key, wire.Signature) : null;
        }
        catch (JsonException) { return null; }
    }

    private bool HasValidSignature()
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Key, out var read);
            return read == Key.Length && key.KeySize == 256 && key.VerifyData(Payload, Signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException) { return false; }
        catch (PlatformNotSupportedException) { return false; } // an impossible or unknown kind of key
    }
}
