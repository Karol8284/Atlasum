using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

public sealed class ResticBackupControlHost
{
    public const string DefaultPipeName = "Atlasum.BackupWorker.Control.v1";
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ResticBackupCoordinator _coordinator;
    private readonly ResticBackupRuntime _runtime;
    private readonly string _pipeName;
    private readonly Func<Guid, BackupTriggerPolicy, Task>? _persistPolicy;
    private readonly ConcurrentDictionary<Guid, BackupProgress> _progress = [];
    private readonly ConcurrentDictionary<Guid, BackupControlCacheEntry> _requestCache = [];

    public ResticBackupControlHost(
        ResticBackupCoordinator coordinator,
        ResticBackupRuntime runtime,
        IBackupProgressSource progressSource,
        string pipeName = DefaultPipeName,
        Func<Guid, BackupTriggerPolicy, Task>? persistPolicy = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        ArgumentNullException.ThrowIfNull(progressSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
        _persistPolicy = persistPolicy;
        progressSource.ProgressChanged += progress => _progress[progress.OperationId] = progress;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var activeClients = new List<Task>();
        while (!cancellationToken.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(
                _pipeName,
                PipeDirection.InOut,
                16,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                64 * 1024,
                64 * 1024);
            try
            {
                await pipe.WaitForConnectionAsync(cancellationToken);
                activeClients.Add(HandleClientAsync(pipe, cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await pipe.DisposeAsync();
                break;
            }
            catch (IOException)
            {
                await pipe.DisposeAsync();
            }
        }

        try
        {
            await Task.WhenAll(activeClients);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task HandleClientAsync(
        NamedPipeServerStream pipe,
        CancellationToken cancellationToken)
    {
        try
        {
            await using (pipe)
            {
                using var reader = new StreamReader(
                    pipe,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 4096,
                    leaveOpen: true);
                var writer = new StreamWriter(
                    pipe,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    bufferSize: 4096,
                    leaveOpen: true)
                {
                    AutoFlush = true,
                    NewLine = "\n"
                };

                var line = await reader.ReadLineAsync(cancellationToken);
                if (string.IsNullOrWhiteSpace(line))
                {
                    return;
                }

                BackupControlResponse response;
                try
                {
                    var request = JsonSerializer.Deserialize<BackupControlRequest>(
                        line,
                        s_jsonOptions)
                        ?? throw new InvalidDataException("The backup control request is empty.");
                    PurgeExpiredRequests();
                    if (request.RequestId == Guid.Empty)
                    {
                        request = request with { RequestId = Guid.NewGuid() };
                    }

                    var cached = _requestCache.GetOrAdd(
                        request.RequestId,
                        _ => new BackupControlCacheEntry(
                            DateTimeOffset.UtcNow,
                            ExecuteAsync(request, cancellationToken)));
                    response = await cached.Response;
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                    or InvalidOperationException
                    or KeyNotFoundException
                    or JsonException)
                {
                    response = new BackupControlResponse(Error: exception.Message);
                }

                await writer.WriteLineAsync(
                    JsonSerializer.Serialize(response, s_jsonOptions).AsMemory(),
                    cancellationToken);
                await writer.FlushAsync(cancellationToken);
                await reader.ReadLineAsync(cancellationToken);
            }
        }
        catch (IOException)
        {
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void PurgeExpiredRequests()
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-5);
        foreach (var entry in _requestCache)
        {
            if (entry.Value.CreatedAtUtc < cutoff &&
                entry.Value.Response.IsCompleted)
            {
                _requestCache.TryRemove(entry.Key, out _);
            }
        }
    }

    private async Task<BackupControlResponse> ExecuteAsync(
        BackupControlRequest request,
        CancellationToken cancellationToken)
    {
        switch (request.Action)
        {
            case BackupControlAction.Snapshot:
                return new BackupControlResponse(
                    Snapshot: new BackupWorkerSnapshot(
                        _coordinator.GetStatuses(),
                        _progress.Values
                            .Where(progress =>
                                progress.State is BackupProgressState.Running or BackupProgressState.Incomplete)
                            .OrderByDescending(progress => progress.OperationId)
                            .ToArray(),
                        _coordinator.GetPolicies(),
                        _coordinator.GetStatusHistory()));
            case BackupControlAction.Trigger when request.Trigger is not null:
                await _runtime.EnqueueAsync(request.Trigger, cancellationToken);
                return new BackupControlResponse();
            case BackupControlAction.Pause when request.JobId is Guid jobId:
                _coordinator.Pause(
                    jobId,
                    request.Reason ?? "Paused by the user.",
                    request.PauseDurationSeconds is > 0
                        ? TimeSpan.FromSeconds(request.PauseDurationSeconds.Value)
                        : null);
                return new BackupControlResponse();
            case BackupControlAction.Resume when request.JobId is Guid jobId:
                _coordinator.Resume(jobId);
                return new BackupControlResponse();
            case BackupControlAction.UpdatePolicy
                when request.JobId is Guid jobId &&
                     request.Policy is not null:
                if (_persistPolicy is not null)
                {
                    await _persistPolicy(jobId, request.Policy);
                }

                _coordinator.UpdateTriggerPolicy(jobId, request.Policy);
                return new BackupControlResponse();
            case BackupControlAction.Verify when request.JobId is Guid jobId:
                return new BackupControlResponse(
                    Verification: await _coordinator.VerifyJobLatestAsync(
                        jobId,
                        cancellationToken));
            default:
                throw new ArgumentException("The backup control request is invalid.");
        }
    }
}

public sealed class ResticBackupControlClient : IBackupWorkerControl
{
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _pipeName;

    public ResticBackupControlClient(
        string pipeName = ResticBackupControlHost.DefaultPipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
    }

    public async Task<BackupWorkerSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            new BackupControlRequest(BackupControlAction.Snapshot),
            cancellationToken);
        return response.Snapshot
            ?? throw new IOException("The backup worker returned no snapshot.");
    }

    public Task TriggerAsync(
        BackupTriggerContext trigger,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            new BackupControlRequest(
                BackupControlAction.Trigger,
                Trigger: trigger),
            cancellationToken);

    public Task PauseAsync(
        Guid jobId,
        string reason,
        TimeSpan? duration = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            new BackupControlRequest(
                BackupControlAction.Pause,
                jobId,
                reason,
                duration is { } value
                    ? checked((long)value.TotalSeconds)
                    : null),
            cancellationToken);

    public Task ResumeAsync(
        Guid jobId,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            new BackupControlRequest(
                BackupControlAction.Resume,
                jobId),
            cancellationToken);

    public Task UpdateTriggerPolicyAsync(
        Guid jobId,
        BackupTriggerPolicy policy,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            new BackupControlRequest(
                BackupControlAction.UpdatePolicy,
                jobId,
                Policy: policy),
            cancellationToken);

    public async Task<BackupVerificationResult> VerifyLatestAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            new BackupControlRequest(
                BackupControlAction.Verify,
                jobId),
            cancellationToken);
        return response.Verification
            ?? throw new IOException(
                "The backup worker returned no verification result.");
    }

    private async Task<BackupControlResponse> SendAsync(
        BackupControlRequest request,
        CancellationToken cancellationToken)
    {
        var identifiedRequest = request with { RequestId = Guid.NewGuid() };
        IOException? lastConnectionError = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return await SendAsyncOnce(
                    identifiedRequest,
                    cancellationToken);
            }
            catch (IOException exception)
            {
                lastConnectionError = exception;
                await Task.Delay(
                    TimeSpan.FromMilliseconds(25 * (attempt + 1)),
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(
                    TimeSpan.FromMilliseconds(25 * (attempt + 1)),
                    cancellationToken);
            }
        }

        throw new IOException(
            "The backup worker control connection remained unstable.",
            lastConnectionError);
    }

    private async Task<BackupControlResponse> SendAsyncOnce(
        BackupControlRequest request,
        CancellationToken cancellationToken)
    {
        await using var pipe = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(
            pipe,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 4096,
            leaveOpen: true);
        await using         var writer = new StreamWriter(
            pipe,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            bufferSize: 4096,
            leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        try
        {
            await writer.WriteLineAsync(
                JsonSerializer.Serialize(request, s_jsonOptions).AsMemory(),
                timeout.Token);
            var responseLine = await reader.ReadLineAsync(timeout.Token);
            if (string.IsNullOrWhiteSpace(responseLine))
            {
                throw new IOException("The backup worker closed the control connection.");
            }

            var response = JsonSerializer.Deserialize<BackupControlResponse>(
                responseLine,
                s_jsonOptions)
                ?? throw new InvalidDataException(
                    "The backup worker returned an empty control response.");
            await writer.WriteLineAsync("ack".AsMemory(), timeout.Token);
            await writer.FlushAsync(timeout.Token);
            if (!string.IsNullOrWhiteSpace(response.Error))
            {
                throw new InvalidOperationException(response.Error);
            }

            return response;
        }
        finally
        {
            try
            {
                await writer.DisposeAsync();
            }
            catch (IOException)
            {
            }
        }
    }
}

internal enum BackupControlAction
{
    Snapshot,
    Trigger,
    Pause,
    Resume,
    UpdatePolicy,
    Verify
}

internal sealed record BackupControlRequest(
    BackupControlAction Action,
    Guid? JobId = null,
    string? Reason = null,
    long? PauseDurationSeconds = null,
    BackupTriggerContext? Trigger = null,
    BackupTriggerPolicy? Policy = null,
    Guid RequestId = default);

internal sealed record BackupControlResponse(
    BackupWorkerSnapshot? Snapshot = null,
    string? Error = null,
    BackupVerificationResult? Verification = null);

internal sealed record BackupControlCacheEntry(
    DateTimeOffset CreatedAtUtc,
    Task<BackupControlResponse> Response);
