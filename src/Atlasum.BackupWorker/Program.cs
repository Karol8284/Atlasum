using System.Runtime.InteropServices;
using Atlasum.Application.Backup;
using Atlasum.Infrastructure.Restic;
using Atlasum.BackupWorker;

if (args.Length == 2 && args[0] == "--validate-config")
{
    _ = ResticBackupConfiguration.Load(args[1]);
    return 0;
}

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine(
        "Atlasum Backup Worker requires Windows Credential Manager.");
    return 10;
}

var configPath = GetArgument(args, "--config")
    ?? throw new ArgumentException("Use --config <path>.");
var configuration = ResticBackupConfiguration.Load(configPath);
var passwordSource = new WindowsCredentialManagerResticPasswordSource();
var engine = new ResticBackupEngine(
    configuration.ToResticOptions(),
    passwordSource);
var verificationService = new ResticBackupVerificationService(engine);
var statusHistory = new ResticBackupStatusHistory(
    configPath + ".status-history.jsonl");
var coordinator = new ResticBackupCoordinator(
    engine,
    configuration.Jobs,
    verificationService: verificationService,
    statusHistory: statusHistory);
var triggerName = GetArgument(args, "--trigger");
if (triggerName is not null)
{
    if (!Enum.TryParse<BackupTriggerKind>(
            triggerName,
            ignoreCase: true,
            out var triggerKind) ||
        triggerKind == BackupTriggerKind.ScheduleTick)
    {
        throw new ArgumentException(
            $"Unsupported one-shot trigger: {triggerName}.",
            nameof(args));
    }

    await coordinator.HandleTriggerAsync(
        new BackupTriggerContext(triggerKind));
    return 0;
}

WindowsBackupEnvironment? environment = null;
var runtime = new ResticBackupRuntime(
    coordinator,
    contextFactory: kind => environment?.CreateContext(kind)
        ?? new BackupTriggerContext(kind));
environment = new WindowsBackupEnvironment(runtime);
environment.Start();
var controlHost = new ResticBackupControlHost(
    coordinator,
    runtime,
    engine,
    persistPolicy: async (jobId, policy) =>
        await ResticBackupConfiguration.SaveTriggerPolicyAsync(
            configPath,
            jobId,
            policy));
using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    shutdown.Cancel();
};
using var signal = PosixSignalRegistration.Create(
    PosixSignal.SIGTERM,
    _ => shutdown.Cancel());
var controlTask = controlHost.RunAsync(shutdown.Token);
try
{
    await runtime.RunAsync(shutdown.Token);
}
finally
{
    shutdown.Cancel();
    await controlTask;
    environment.Dispose();
}
return 0;

static string? GetArgument(string[] arguments, string name)
{
    var index = Array.IndexOf(arguments, name);
    if (index < 0)
    {
        return null;
    }

    if (index + 1 >= arguments.Length ||
        string.IsNullOrWhiteSpace(arguments[index + 1]))
    {
        throw new ArgumentException($"{name} requires a value.");
    }

    return arguments[index + 1];
}
