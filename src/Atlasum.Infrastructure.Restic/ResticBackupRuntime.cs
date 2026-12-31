using System.Threading.Channels;
using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

public sealed class ResticBackupRuntime
{
    private readonly ResticBackupCoordinator _coordinator;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _schedulePollInterval;
    private readonly Func<BackupTriggerKind, BackupTriggerContext> _contextFactory;
    private readonly Channel<BackupTriggerContext> _triggers = Channel.CreateBounded<BackupTriggerContext>(
        new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    private int _isRunning;

    public ResticBackupRuntime(
        ResticBackupCoordinator coordinator,
        TimeProvider? timeProvider = null,
        TimeSpan? schedulePollInterval = null,
        Func<BackupTriggerKind, BackupTriggerContext>? contextFactory = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _schedulePollInterval = schedulePollInterval ?? TimeSpan.FromMinutes(1);
        _contextFactory = contextFactory ?? (kind => new BackupTriggerContext(kind));
        if (_schedulePollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(schedulePollInterval));
        }
    }

    public ValueTask EnqueueAsync(
        BackupTriggerContext trigger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return _triggers.Writer.WriteAsync(trigger, cancellationToken);
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
        {
            throw new InvalidOperationException("The restic backup runtime is already running.");
        }

        try
        {
            await _coordinator.HandleTriggerAsync(
                _contextFactory(BackupTriggerKind.Startup),
                stoppingToken);
            using var timer = new PeriodicTimer(
                _schedulePollInterval,
                _timeProvider);
            var scheduleTick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
            var triggerAvailable = _triggers.Reader.WaitToReadAsync(stoppingToken).AsTask();
            while (!stoppingToken.IsCancellationRequested)
            {
                var completed = await Task.WhenAny(scheduleTick, triggerAvailable);
                if (completed == scheduleTick)
                {
                    if (await scheduleTick)
                    {
                        await _coordinator.HandleTriggerAsync(
                            _contextFactory(BackupTriggerKind.ScheduleTick),
                            stoppingToken);
                        await _coordinator.RunDueVerificationsAsync(stoppingToken);
                    }

                    scheduleTick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
                    continue;
                }

                if (await triggerAvailable)
                {
                    while (_triggers.Reader.TryRead(out var trigger))
                    {
                        await _coordinator.HandleTriggerAsync(trigger, stoppingToken);
                    }
                }

                triggerAvailable = _triggers.Reader.WaitToReadAsync(stoppingToken).AsTask();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            await _coordinator.HandleTriggerAsync(
                _contextFactory(BackupTriggerKind.Shutdown),
                CancellationToken.None);
            Interlocked.Exchange(ref _isRunning, 0);
        }
    }
}
