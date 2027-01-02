using Atlasum.Infrastructure.Vault;
using Atlasum.Core.Inventory;
using Atlasum.Infrastructure.FileSystem;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Atlasum.Web.Pages;

/// <summary>
/// Handles Cryptomator CLI mount and lock operations inside the host process.
/// </summary>
[ValidateAntiForgeryToken]
public sealed class CryptomatorPageModel : PageModel
{
    private readonly CryptomatorCliService _cryptomator;
    private readonly LocalLogicalVaultCatalog _logicalCatalog;
    private readonly LocalArchiveDiskCatalog _diskCatalog;
    private readonly LogicalVaultMountCoordinator _logicalCoordinator;

    public CryptomatorPageModel(
        CryptomatorCliService cryptomator,
        LocalLogicalVaultCatalog logicalCatalog,
        LocalArchiveDiskCatalog diskCatalog,
        LogicalVaultMountCoordinator logicalCoordinator)
    {
        _cryptomator = cryptomator;
        _logicalCatalog = logicalCatalog;
        _diskCatalog = diskCatalog;
        _logicalCoordinator = logicalCoordinator;
    }

    [BindProperty]
    public string? VaultPath { get; set; }

    [BindProperty]
    public string? MountPoint { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty]
    public string? LogicalVaultName { get; set; }

    [BindProperty]
    public string? SharedMountRoot { get; set; }

    [BindProperty]
    public string? MappingsText { get; set; }

    [BindProperty]
    public Guid LogicalVaultId { get; set; }

    [BindProperty]
    public string? PasswordsText { get; set; }

    public CryptomatorCliStatus Status { get; private set; } =
        new(false, null, null, null);

    public string? Message { get; private set; }

    public IReadOnlyList<LogicalVaultMountStatus> LogicalVaultStatuses { get; private set; } = [];

    public void OnGet()
    {
        Status = _cryptomator.GetStatus();
        ReloadLogicalVaults();
    }

    public async Task<IActionResult> OnPostUnlockAsync()
    {
        Status = _cryptomator.GetStatus();
        try
        {
            var result = await _cryptomator.UnlockAsync(
                VaultPath ?? string.Empty,
                MountPoint ?? string.Empty,
                Password ?? string.Empty,
                HttpContext.RequestAborted);
            Message = result.Message;
            Status = _cryptomator.GetStatus();
        }
        finally
        {
            Password = null;
        }

        return Page();
    }

    public IActionResult OnPostLock()
    {
        var result = _cryptomator.Lock();
        Message = result.Message;
        Status = _cryptomator.GetStatus();
        Password = null;
        return Page();
    }

    public IActionResult OnPostRegisterLogicalVault()
    {
        try
        {
            var mappings = ParseMappings(MappingsText);
            var registeredDiskIds = _diskCatalog.List()
                .Select(disk => disk.Id)
                .ToHashSet();
            if (mappings.Any(mapping => !registeredDiskIds.Contains(mapping.DiskId)))
            {
                throw new ArgumentException(
                    "Every logical vault mapping must use a registered archive disk.");
            }

            var vault = _logicalCatalog.Register(
                LogicalVaultName ?? string.Empty,
                SharedMountRoot ?? string.Empty,
                mappings);
            Message = $"Zarejestrowano logiczny vault: {vault.Name}";
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or DirectoryNotFoundException
            or InvalidOperationException)
        {
            Message = exception.Message;
        }
        finally
        {
            LogicalVaultName = null;
            SharedMountRoot = null;
            MappingsText = null;
        }

        Status = _cryptomator.GetStatus();
        ReloadLogicalVaults();
        return Page();
    }

    public async Task<IActionResult> OnPostUnlockLogicalVaultAsync()
    {
        try
        {
            var passwords = ParsePasswords(PasswordsText);
            var result = await _logicalCoordinator.UnlockAsync(
                LogicalVaultId,
                passwords,
                HttpContext.RequestAborted);
            Message = result.IsSuccess
                ? "Wszystkie podłączone dyski logicznego vaulta zostały odblokowane."
                : string.Join(Environment.NewLine, result.Failures);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException)
        {
            Message = exception.Message;
        }
        finally
        {
            PasswordsText = null;
        }

        Status = _cryptomator.GetStatus();
        ReloadLogicalVaults();
        return Page();
    }

    public IActionResult OnPostLockLogicalVault()
    {
        try
        {
            var results = _logicalCoordinator.Lock(LogicalVaultId);
            Message = results.All(result => result.IsSuccess)
                ? "Logiczny vault został zamknięty."
                : string.Join(Environment.NewLine, results.Select(result => result.Message));
        }
        catch (InvalidOperationException exception)
        {
            Message = exception.Message;
        }

        Status = _cryptomator.GetStatus();
        ReloadLogicalVaults();
        return Page();
    }

    private void ReloadLogicalVaults()
    {
        LogicalVaultStatuses = _logicalCatalog.List()
            .Select(vault => _logicalCoordinator.GetStatus(vault))
            .ToArray();
    }

    private static IReadOnlyList<LogicalVaultDiskMapping> ParseMappings(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Provide at least one logical vault disk mapping.");
        }

        var mappings = new List<LogicalVaultDiskMapping>();
        foreach (var line in text.Split(
                     ['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|');
            if (parts.Length != 4
                || !Guid.TryParse(parts[0].Trim(), out var diskId))
            {
                throw new ArgumentException(
                    "Mapping format: DiskId|DiskLabel|VaultRelativePath|MountSubfolderName.");
            }

            mappings.Add(new LogicalVaultDiskMapping(
                diskId,
                parts[1].Trim(),
                parts[2].Trim(),
                parts[3].Trim()));
        }

        return mappings;
    }

    private static IReadOnlyDictionary<Guid, string> ParsePasswords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new Dictionary<Guid, string>();
        }

        var passwords = new Dictionary<Guid, string>();
        foreach (var line in text.Split(
                     ['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0
                || !Guid.TryParse(line[..separator].Trim(), out var diskId))
            {
                throw new ArgumentException(
                    "Password format: DiskId=VaultPassword.");
            }

            passwords[diskId] = line[(separator + 1)..];
        }

        return passwords;
    }
}
