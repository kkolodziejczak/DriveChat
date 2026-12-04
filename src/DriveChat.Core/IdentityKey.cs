using System.Security.Cryptography;

namespace DriveChat.Core;

/// <summary>A key that signs. Its public half is the identity others approve.</summary>
public sealed class IdentityKey(ECDsa key) : IDisposable
{
    public byte[] PublicKey { get; } = key.ExportSubjectPublicKeyInfo();
    public string Id => IdOf(PublicKey);

    public static string IdOf(byte[] publicKey) => Convert.ToHexStringLower(SHA256.HashData(publicKey));

    public static IdentityKey New() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    /// <summary>The whole key as bytes, for <see cref="Of"/>.</summary>
    public byte[] Export() => key.ExportPkcs8PrivateKey();

    public static IdentityKey Of(byte[] exported)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportPkcs8PrivateKey(exported, out var read);
            return read == exported.Length && key.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value
                ? new IdentityKey(key) : throw new CryptographicException("This is not a DriveChat key.");
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    public byte[] Sign(byte[] data) => key.SignData(data, HashAlgorithmName.SHA256);

    public void Dispose() => key.Dispose();
}
