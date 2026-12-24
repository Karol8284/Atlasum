using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace Atlasum.SecureSync;

/// <summary>
/// Owns one in-memory device identity for the SecureSync design preview.
/// </summary>
public sealed class DeviceIdentity : IDisposable
{
    private byte[]? _signingPrivateKey;
    private byte[]? _agreementPrivateKey;
    private readonly byte[] _signingPublicKey;
    private readonly byte[] _agreementPublicKey;
    private bool _disposed;

    private DeviceIdentity(
        Guid deviceId,
        byte[] signingPrivateKey,
        byte[] signingPublicKey,
        byte[] agreementPrivateKey,
        byte[] agreementPublicKey)
    {
        DeviceId = deviceId;
        _signingPrivateKey = signingPrivateKey;
        _signingPublicKey = signingPublicKey;
        _agreementPrivateKey = agreementPrivateKey;
        _agreementPublicKey = agreementPublicKey;
    }

    /// <summary>
    /// Gets the stable device identity.
    /// </summary>
    public Guid DeviceId { get; }

    /// <summary>
    /// Creates an in-memory synthetic device identity.
    /// </summary>
    public static DeviceIdentity Create(Guid? deviceId = null)
    {
        var random = new SecureRandom();
        var signing = new Ed25519PrivateKeyParameters(random);
        var signingPublic = signing.GeneratePublicKey();
        var agreementGenerator = new X25519KeyPairGenerator();
        agreementGenerator.Init(new X25519KeyGenerationParameters(random));
        var agreement = agreementGenerator.GenerateKeyPair();
        var agreementPrivate = (X25519PrivateKeyParameters)agreement.Private;
        var agreementPublic = (X25519PublicKeyParameters)agreement.Public;

        return new DeviceIdentity(
            deviceId ?? Guid.NewGuid(),
            signing.GetEncoded(),
            signingPublic.GetEncoded(),
            agreementPrivate.GetEncoded(),
            agreementPublic.GetEncoded());
    }

    /// <summary>
    /// Gets a copy of the public device descriptor.
    /// </summary>
    public DevicePublicIdentity GetPublicIdentity()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new DevicePublicIdentity(
            DeviceId,
            _signingPublicKey.ToArray(),
            _agreementPublicKey.ToArray());
    }

    internal byte[] Sign(byte[] data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var key = new Ed25519PrivateKeyParameters(_signingPrivateKey);
        var signer = new Ed25519Signer();
        signer.Init(true, key);
        signer.BlockUpdate(data);
        return signer.GenerateSignature();
    }

    internal byte[] CalculateAgreement(byte[] publicKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var agreement = new Org.BouncyCastle.Crypto.Agreement.X25519Agreement();
        agreement.Init(new X25519PrivateKeyParameters(_agreementPrivateKey));
        var shared = new byte[agreement.AgreementSize];
        agreement.CalculateAgreement(new X25519PublicKeyParameters(publicKey), shared, 0);
        return shared;
    }

    /// <summary>
    /// Clears in-memory private-key material.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_signingPrivateKey is not null)
        {
            CryptographicOperations.ZeroMemory(_signingPrivateKey);
            _signingPrivateKey = null;
        }

        if (_agreementPrivateKey is not null)
        {
            CryptographicOperations.ZeroMemory(_agreementPrivateKey);
            _agreementPrivateKey = null;
        }
    }
}

/// <summary>
/// Represents the public, non-secret identity of a synchronization device.
/// </summary>
public sealed class DevicePublicIdentity
{
    private readonly byte[] _signingPublicKey;
    private readonly byte[] _agreementPublicKey;

    /// <summary>
    /// Creates a public identity from encoded standard public keys.
    /// </summary>
    public DevicePublicIdentity(Guid deviceId, byte[] signingPublicKey, byte[] agreementPublicKey)
    {
        DeviceId = deviceId;
        _signingPublicKey = Validate(signingPublicKey, 32, nameof(signingPublicKey));
        _agreementPublicKey = Validate(agreementPublicKey, 32, nameof(agreementPublicKey));
    }

    /// <summary>
    /// Gets the stable device identity.
    /// </summary>
    public Guid DeviceId { get; }

    internal byte[] AgreementPublicKey => _agreementPublicKey.ToArray();

    internal byte[] CanonicalBytes => SecureSyncEncoding.EncodeDevice(this);

    /// <summary>
    /// Gets a copy of the Ed25519 public key.
    /// </summary>
    public byte[] GetSigningPublicKey() => _signingPublicKey.ToArray();

    /// <summary>
    /// Gets a copy of the X25519 public key.
    /// </summary>
    public byte[] GetAgreementPublicKey() => _agreementPublicKey.ToArray();

    internal bool Verify(byte[] data, byte[] signature)
    {
        var key = new Ed25519PublicKeyParameters(_signingPublicKey);
        var verifier = new Ed25519Signer();
        verifier.Init(false, key);
        verifier.BlockUpdate(data);
        return verifier.VerifySignature(signature);
    }

    private static byte[] Validate(byte[] value, int length, string name)
    {
        ArgumentNullException.ThrowIfNull(value, name);
        if (value.Length != length)
        {
            throw new ArgumentException($"The {name} must contain exactly {length} bytes.", name);
        }

        return value.ToArray();
    }
}
