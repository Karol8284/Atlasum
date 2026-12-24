using System.Security.Cryptography;

namespace Atlasum.SecureSync;

/// <summary>
/// Represents a one-time out-of-band code used to authenticate a pairing invitation.
/// </summary>
public sealed class PairingCode : IDisposable
{
    private byte[]? _bytes;

    private PairingCode(byte[] bytes)
    {
        _bytes = bytes;
    }

    /// <summary>
    /// Creates a 256-bit cryptographic pairing code.
    /// </summary>
    public static PairingCode Create() =>
        new(SecureSyncCrypto.RandomBytes(32));

    /// <summary>
    /// Parses a 64-character hexadecimal pairing code.
    /// </summary>
    public static PairingCode FromHex(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length != 64)
        {
            throw new ArgumentException("The pairing code must contain exactly 64 hexadecimal characters.", nameof(value));
        }

        try
        {
            return new PairingCode(Convert.FromHexString(value));
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("The pairing code is not valid hexadecimal data.", nameof(value), exception);
        }
    }

    /// <summary>
    /// Gets a single unambiguous textual representation for the out-of-band channel.
    /// </summary>
    public string ToHex()
    {
        ObjectDisposedException.ThrowIf(_bytes is null, this);
        return Convert.ToHexString(_bytes).ToLowerInvariant();
    }

    internal byte[] Hash()
    {
        ObjectDisposedException.ThrowIf(_bytes is null, this);
        return SHA256.HashData(_bytes);
    }

    internal byte[] CreateProof(byte[] data)
    {
        ObjectDisposedException.ThrowIf(_bytes is null, this);
        return HMACSHA256.HashData(_bytes, data);
    }

    /// <summary>
    /// Clears the in-memory pairing code.
    /// </summary>
    public void Dispose()
    {
        if (_bytes is not null)
        {
            CryptographicOperations.ZeroMemory(_bytes);
            _bytes = null;
        }
    }
}

/// <summary>
/// Contains the signed invitation and the one-time code displayed outside the transport.
/// </summary>
public sealed class PairingOffer : IDisposable
{
    internal PairingOffer(PairingInvitation invitation, PairingCode code)
    {
        Invitation = invitation;
        Code = code;
    }

    /// <summary>
    /// Gets the signed invitation safe to send over an untrusted transport.
    /// </summary>
    public PairingInvitation Invitation { get; }

    /// <summary>
    /// Gets the one-time code that must be transferred and confirmed out-of-band.
    /// </summary>
    public PairingCode Code { get; }

    /// <summary>
    /// Clears the in-process pairing code.
    /// </summary>
    public void Dispose() => Code.Dispose();
}

/// <summary>
/// Represents one signed device-pairing invitation.
/// </summary>
public sealed class PairingInvitation
{
    internal PairingInvitation(
        Guid invitationId,
        DevicePublicIdentity identity,
        byte[] codeHash,
        byte[] codeProof,
        byte[] signature)
    {
        InvitationId = invitationId;
        Identity = identity;
        CodeHash = codeHash.ToArray();
        CodeProof = codeProof.ToArray();
        Signature = signature.ToArray();
    }

    /// <summary>
    /// Reconstructs a validated invitation received over an untrusted transport.
    /// </summary>
    public static PairingInvitation FromWire(
        Guid invitationId,
        DevicePublicIdentity identity,
        byte[] codeHash,
        byte[] codeProof,
        byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ValidateField(codeHash, 32, nameof(codeHash));
        ValidateField(codeProof, 32, nameof(codeProof));
        ValidateField(signature, 64, nameof(signature));
        return new PairingInvitation(invitationId, identity, codeHash, codeProof, signature);
    }

    /// <summary>
    /// Gets the invitation identity.
    /// </summary>
    public Guid InvitationId { get; }

    /// <summary>
    /// Gets the initiator public identity.
    /// </summary>
    public DevicePublicIdentity Identity { get; }

    internal byte[] CodeHash { get; }
    internal byte[] CodeProof { get; }
    internal byte[] Signature { get; }

    /// <summary>
    /// Gets a copy of the out-of-band code commitment.
    /// </summary>
    public byte[] GetCodeHash() => CodeHash.ToArray();

    /// <summary>
    /// Gets a copy of the secret-derived, identity-bound invitation proof.
    /// </summary>
    public byte[] GetCodeProof() => CodeProof.ToArray();

    /// <summary>
    /// Gets a copy of the Ed25519 invitation signature.
    /// </summary>
    public byte[] GetSignature() => Signature.ToArray();

    internal byte[] Hash() => SHA256.HashData(SecureSyncEncoding.PairingInvitationPayload(
        InvitationId,
        CodeHash,
        CodeProof,
        Identity));

    private static void ValidateField(byte[] value, int length, string name)
    {
        ArgumentNullException.ThrowIfNull(value, name);
        if (value.Length != length)
        {
            throw new ArgumentException($"The {name} must contain exactly {length} bytes.", name);
        }
    }
}

/// <summary>
/// Represents the signed answer returned by the accepting device.
/// </summary>
public sealed class PairingAcceptance
{
    internal PairingAcceptance(PairingResponse response, DevicePublicIdentity peer)
    {
        Response = response;
        Peer = peer;
    }

    /// <summary>
    /// Gets the signed response safe to return to the initiator.
    /// </summary>
    public PairingResponse Response { get; }

    /// <summary>
    /// Gets the verified initiator identity the accepting device may trust.
    /// </summary>
    public DevicePublicIdentity Peer { get; }
}

/// <summary>
/// Represents an authenticated response to one invitation.
/// </summary>
public sealed class PairingResponse
{
    internal PairingResponse(
        Guid invitationId,
        byte[] invitationHash,
        byte[] codeHash,
        byte[] codeProof,
        DevicePublicIdentity identity,
        byte[] signature)
    {
        InvitationId = invitationId;
        InvitationHash = invitationHash.ToArray();
        CodeHash = codeHash.ToArray();
        CodeProof = codeProof.ToArray();
        Identity = identity;
        Signature = signature.ToArray();
    }

    /// <summary>
    /// Reconstructs a validated response received over an untrusted transport.
    /// </summary>
    public static PairingResponse FromWire(
        Guid invitationId,
        byte[] invitationHash,
        byte[] codeHash,
        byte[] codeProof,
        DevicePublicIdentity identity,
        byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ValidateField(invitationHash, 32, nameof(invitationHash));
        ValidateField(codeHash, 32, nameof(codeHash));
        ValidateField(codeProof, 32, nameof(codeProof));
        ValidateField(signature, 64, nameof(signature));
        return new PairingResponse(
            invitationId,
            invitationHash,
            codeHash,
            codeProof,
            identity,
            signature);
    }

    /// <summary>
    /// Gets the answered invitation identity.
    /// </summary>
    public Guid InvitationId { get; }

    /// <summary>
    /// Gets the accepting device public identity.
    /// </summary>
    public DevicePublicIdentity Identity { get; }

    internal byte[] InvitationHash { get; }
    internal byte[] CodeHash { get; }
    internal byte[] CodeProof { get; }
    internal byte[] Signature { get; }

    /// <summary>
    /// Gets a copy of the invitation commitment.
    /// </summary>
    public byte[] GetInvitationHash() => InvitationHash.ToArray();

    /// <summary>
    /// Gets a copy of the out-of-band code commitment.
    /// </summary>
    public byte[] GetCodeHash() => CodeHash.ToArray();

    /// <summary>
    /// Gets a copy of the secret-derived, identity-bound pairing proof.
    /// </summary>
    public byte[] GetCodeProof() => CodeProof.ToArray();

    /// <summary>
    /// Gets a copy of the Ed25519 response signature.
    /// </summary>
    public byte[] GetSignature() => Signature.ToArray();

    private static void ValidateField(byte[] value, int length, string name)
    {
        ArgumentNullException.ThrowIfNull(value, name);
        if (value.Length != length)
        {
            throw new ArgumentException($"The {name} must contain exactly {length} bytes.", name);
        }
    }
}

/// <summary>
/// Implements explicit Ed25519-signed, out-of-band-confirmed device pairing.
/// </summary>
public static class PairingProtocol
{
    /// <summary>
    /// Creates one signed invitation and one-time out-of-band code.
    /// </summary>
    public static PairingOffer CreateOffer(DeviceIdentity initiator)
    {
        ArgumentNullException.ThrowIfNull(initiator);
        var code = PairingCode.Create();
        try
        {
            var invitationId = Guid.NewGuid();
            var identity = initiator.GetPublicIdentity();
            var codeHash = code.Hash();
            var basePayload = SecureSyncEncoding.PairingPayload(invitationId, codeHash, identity);
            var codeProof = code.CreateProof(basePayload);
            var payload = SecureSyncEncoding.PairingInvitationPayload(
                invitationId,
                codeHash,
                codeProof,
                identity);
            try
            {
                return new PairingOffer(
                    new PairingInvitation(
                        invitationId,
                        identity,
                        codeHash,
                        codeProof,
                        initiator.Sign(payload)),
                    code);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(codeProof);
            }
        }
        catch
        {
            code.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Accepts an invitation only after the user confirms the out-of-band code.
    /// </summary>
    public static PairingAcceptance Accept(
        DeviceIdentity acceptor,
        PairingInvitation invitation,
        PairingCode enteredCode)
    {
        ArgumentNullException.ThrowIfNull(acceptor);
        ArgumentNullException.ThrowIfNull(invitation);
        ArgumentNullException.ThrowIfNull(enteredCode);

        var enteredHash = enteredCode.Hash();
        if (!CryptographicOperations.FixedTimeEquals(enteredHash, invitation.CodeHash))
        {
            CryptographicOperations.ZeroMemory(enteredHash);
            throw new PairingRejectedException("The out-of-band pairing code does not match.");
        }

        var expectedInvitationProof = enteredCode.CreateProof(
            SecureSyncEncoding.PairingPayload(
                invitation.InvitationId,
                invitation.CodeHash,
                invitation.Identity));
        if (!CryptographicOperations.FixedTimeEquals(
                expectedInvitationProof,
                invitation.CodeProof))
        {
            CryptographicOperations.ZeroMemory(enteredHash);
            CryptographicOperations.ZeroMemory(expectedInvitationProof);
            throw new PairingRejectedException(
                "The invitation proof was not derived from the confirmed out-of-band code.");
        }

        CryptographicOperations.ZeroMemory(expectedInvitationProof);
        var invitationPayload = SecureSyncEncoding.PairingInvitationPayload(
            invitation.InvitationId,
            invitation.CodeHash,
            invitation.CodeProof,
            invitation.Identity);
        if (!invitation.Identity.Verify(invitationPayload, invitation.Signature))
        {
            throw new PairingRejectedException("The pairing invitation signature is invalid.");
        }

        var identity = acceptor.GetPublicIdentity();
        var invitationHash = invitation.Hash();
        var codeProof = enteredCode.CreateProof(
            SecureSyncEncoding.PairingProofData(invitationHash, identity));
        try
        {
            var responsePayload = SecureSyncEncoding.PairingResponsePayload(
                invitation.InvitationId,
                invitationHash,
                enteredHash,
                codeProof,
                identity);
            var response = new PairingResponse(
                invitation.InvitationId,
                invitationHash,
                enteredHash,
                codeProof,
                identity,
                acceptor.Sign(responsePayload));
            return new PairingAcceptance(response, invitation.Identity);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(enteredHash);
            CryptographicOperations.ZeroMemory(codeProof);
        }
    }

    /// <summary>
    /// Completes an offer and returns the verified peer accepted by the initiator.
    /// </summary>
    public static DevicePublicIdentity Complete(
        DeviceIdentity initiator,
        PairingOffer offer,
        PairingResponse response)
    {
        ArgumentNullException.ThrowIfNull(initiator);
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(response);
        if (response.InvitationId != offer.Invitation.InvitationId ||
            initiator.DeviceId != offer.Invitation.Identity.DeviceId)
        {
            throw new PairingRejectedException("The pairing response does not match the active invitation.");
        }

        var codeHash = offer.Code.Hash();
        var expectedProof = offer.Code.CreateProof(
            SecureSyncEncoding.PairingProofData(
                response.InvitationHash,
                response.Identity));
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(codeHash, response.CodeHash) ||
                !CryptographicOperations.FixedTimeEquals(expectedProof, response.CodeProof) ||
                !CryptographicOperations.FixedTimeEquals(offer.Invitation.Hash(), response.InvitationHash))
            {
                throw new PairingRejectedException("The pairing response commitment does not match.");
            }

            var responsePayload = SecureSyncEncoding.PairingResponsePayload(
                response.InvitationId,
                response.InvitationHash,
                response.CodeHash,
                response.CodeProof,
                response.Identity);
            if (!response.Identity.Verify(responsePayload, response.Signature))
            {
                throw new PairingRejectedException("The pairing response signature is invalid.");
            }

            return response.Identity;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(codeHash);
            CryptographicOperations.ZeroMemory(expectedProof);
        }
    }
}

/// <summary>
/// Indicates that an out-of-band or signature pairing condition was not met.
/// </summary>
public sealed class PairingRejectedException : Exception
{
    /// <summary>
    /// Creates a pairing rejection without exposing secret code material.
    /// </summary>
    public PairingRejectedException(string message)
        : base(message)
    {
    }
}
