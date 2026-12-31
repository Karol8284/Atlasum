using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using Atlasum.Application.Backup;
using Atlasum.Infrastructure.Restic;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Networking.Connectivity;

namespace Atlasum.BackupWorker;

internal sealed class WindowsBackupEnvironment : IDisposable
{
    private readonly ResticBackupRuntime _runtime;
    private readonly ConcurrentDictionary<string, byte> _connectedDeviceIds = [];
    private readonly DeviceWatcher[] _watchers;
    private readonly CancellationTokenSource _dispose = new();
    private bool _disposed;

    public WindowsBackupEnvironment(ResticBackupRuntime runtime)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _watchers =
        [
            DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelector()),
            DeviceInformation.CreateWatcher(DeviceClass.PortableStorageDevice)
        ];
    }

    public BackupTriggerContext CreateContext(BackupTriggerKind kind)
    {
        var profile = NetworkInformation.GetInternetConnectionProfile();
        var isConnected = profile is not null &&
            profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None;
        var isMetered = profile is not null &&
            profile.GetConnectionCost().NetworkCostType != NetworkCostType.Unrestricted;
        return new BackupTriggerContext(
            kind,
            isConnected,
            isMetered,
            profile?.ProfileName,
            _connectedDeviceIds.Keys.ToArray());
    }

    public void Start()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        foreach (var watcher in _watchers)
        {
            watcher.Added += OnDeviceAdded;
            watcher.Removed += OnDeviceRemoved;
            watcher.Start();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        foreach (var watcher in _watchers)
        {
            watcher.Added -= OnDeviceAdded;
            watcher.Removed -= OnDeviceRemoved;
            if (watcher.Status is DeviceWatcherStatus.Created
                or DeviceWatcherStatus.Started
                or DeviceWatcherStatus.EnumerationCompleted
                or DeviceWatcherStatus.Stopping)
            {
                watcher.Stop();
            }
        }

        _dispose.Cancel();
        _dispose.Dispose();
    }

    private async void OnNetworkAddressChanged(object? sender, EventArgs eventArgs)
    {
        try
        {
            await _runtime.EnqueueAsync(
                CreateContext(BackupTriggerKind.NetworkConnected),
                _dispose.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void OnDeviceAdded(
        DeviceWatcher sender,
        DeviceInformation device)
    {
        if (_connectedDeviceIds.TryAdd(device.Id, 0))
        {
            try
            {
                await _runtime.EnqueueAsync(
                    CreateContext(BackupTriggerKind.DeviceConnected),
                    _dispose.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private void OnDeviceRemoved(
        DeviceWatcher sender,
        DeviceInformationUpdate update)
    {
        _connectedDeviceIds.TryRemove(update.Id, out _);
    }
}
