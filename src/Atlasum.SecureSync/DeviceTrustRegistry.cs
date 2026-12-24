namespace Atlasum.SecureSync;

/// <summary>
/// Stores approved device identities and explicit revocation state for one local device.
/// </summary>
public sealed class DeviceTrustRegistry
{
    private readonly Dictionary<Guid, TrustEntry> _devices = [];

    /// <summary>
    /// Creates a registry with the local device approved.
    /// </summary>
    public DeviceTrustRegistry(DevicePublicIdentity localDevice)
    {
        ArgumentNullException.ThrowIfNull(localDevice);
        LocalDeviceId = localDevice.DeviceId;
        _devices[localDevice.DeviceId] = new TrustEntry(localDevice, IsRevoked: false);
    }

    /// <summary>
    /// Gets the local device identity.
    /// </summary>
    public Guid LocalDeviceId { get; }

    /// <summary>
    /// Explicitly trusts a verified paired identity.
    /// </summary>
    public void Trust(DevicePublicIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (_devices.TryGetValue(identity.DeviceId, out var existing) &&
            !existing.Identity.GetSigningPublicKey()
                .AsSpan()
                .SequenceEqual(identity.GetSigningPublicKey()))
        {
            throw new InvalidOperationException("A different identity is already registered for this device ID.");
        }

        _devices[identity.DeviceId] = new TrustEntry(identity, IsRevoked: false);
    }

    /// <summary>
    /// Explicitly revokes an already trusted peer.
    /// </summary>
    public void Revoke(Guid deviceId)
    {
        if (deviceId == LocalDeviceId)
        {
            throw new InvalidOperationException("The local device cannot revoke itself through the peer registry.");
        }

        if (_devices.TryGetValue(deviceId, out var existing))
        {
            _devices[deviceId] = existing with { IsRevoked = true };
            return;
        }

        throw new KeyNotFoundException("The device was not previously trusted.");
    }

    /// <summary>
    /// Gets whether the identity currently owns approved access.
    /// </summary>
    public bool IsTrusted(Guid deviceId) =>
        _devices.TryGetValue(deviceId, out var entry) && !entry.IsRevoked;

    /// <summary>
    /// Gets a verified trusted peer identity.
    /// </summary>
    public DevicePublicIdentity Get(Guid deviceId)
    {
        if (!_devices.TryGetValue(deviceId, out var entry) || entry.IsRevoked)
        {
            throw new DeviceTrustException($"The device is not currently trusted: {deviceId:D}");
        }

        return entry.Identity;
    }

    /// <summary>
    /// Lists approved identities for envelope encryption.
    /// </summary>
    public IReadOnlyList<DevicePublicIdentity> ApprovedDevices() =>
        _devices.Values
            .Where(entry => !entry.IsRevoked)
            .Select(entry => entry.Identity)
            .OrderBy(entry => entry.DeviceId)
            .ToArray();

    private sealed record TrustEntry(DevicePublicIdentity Identity, bool IsRevoked);
}

/// <summary>
/// Indicates that an operation requires an approved device identity.
/// </summary>
public sealed class DeviceTrustException : Exception
{
    /// <summary>
    /// Creates a trust failure.
    /// </summary>
    public DeviceTrustException(string message)
        : base(message)
    {
    }
}
