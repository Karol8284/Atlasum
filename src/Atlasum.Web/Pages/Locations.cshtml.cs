using Atlasum.Infrastructure.FileSystem;
using Atlasum.Core.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Atlasum.Web.Pages;

/// <summary>
/// Handles host-owned storage locations without exposing them to shared application contracts.
/// </summary>
[ValidateAntiForgeryToken]
public sealed class LocationsPageModel : PageModel
{
    private readonly LocalHostLocationRegistry _registry;
    private readonly LocalArchiveDiskCatalog _diskCatalog;
    private readonly IArchiveDiskWriteRouter _writeRouter;

    public LocationsPageModel(
        LocalHostLocationRegistry registry,
        LocalArchiveDiskCatalog diskCatalog,
        IArchiveDiskWriteRouter writeRouter)
    {
        _registry = registry;
        _diskCatalog = diskCatalog;
        _writeRouter = writeRouter;
    }

    [BindProperty]
    public string? Label { get; set; }

    [BindProperty]
    public string? FullPath { get; set; }

    [BindProperty]
    public HostLocationKind Kind { get; set; } = HostLocationKind.Source;

    [BindProperty]
    public Guid LocationId { get; set; }

    [BindProperty]
    public string? DiskLabel { get; set; }

    [BindProperty]
    public string? DiskRootPath { get; set; }

    [BindProperty]
    public long RequiredBytes { get; set; } = 1_000_000_000;

    [BindProperty]
    public long SafetyReserveBytes { get; set; } = 10_000_000_000;

    [BindProperty]
    public Guid? PreferredDiskId { get; set; }

    public IReadOnlyList<HostLocation> Locations { get; private set; } = [];

    public IReadOnlyList<ArchiveDiskStatus> Disks { get; private set; } = [];

    public ArchiveDiskWriteSelection? WriteSelection { get; private set; }

    public string? Message { get; private set; }

    public void OnGet()
    {
        Locations = _registry.List(includeHidden: true);
        Disks = _diskCatalog.List()
            .Select(disk => _diskCatalog.GetStatus(disk))
            .ToArray();
    }

    public IActionResult OnPostRegister()
    {
        try
        {
            var location = _registry.Register(Label ?? string.Empty, FullPath ?? string.Empty, Kind);
            Message = $"Zarejestrowano lokalizację: {location.Label}";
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
            Label = null;
            FullPath = null;
        }

        Locations = _registry.List(includeHidden: true);
        Disks = _diskCatalog.List()
            .Select(disk => _diskCatalog.GetStatus(disk))
            .ToArray();
        return Page();
    }

    public IActionResult OnPostRegisterDisk()
    {
        try
        {
            var disk = _diskCatalog.Register(
                DiskLabel ?? string.Empty,
                DiskRootPath ?? string.Empty);
            Message = $"Zarejestrowano dysk: {disk.Label}";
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
            DiskLabel = null;
            DiskRootPath = null;
        }

        Locations = _registry.List(includeHidden: true);
        Disks = _diskCatalog.List()
            .Select(disk => _diskCatalog.GetStatus(disk))
            .ToArray();
        return Page();
    }

    public IActionResult OnPostSelectWriteDisk()
    {
        try
        {
            WriteSelection = _writeRouter.Select(
                RequiredBytes,
                SafetyReserveBytes,
                PreferredDiskId);
            Message = WriteSelection.IsAutomatic
                ? $"Automatycznie wybrano dysk: {WriteSelection.Disk.Label}"
                : $"Wybrano dysk: {WriteSelection.Disk.Label}";
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException
            or OverflowException)
        {
            Message = exception.Message;
        }

        Locations = _registry.List(includeHidden: true);
        Disks = _diskCatalog.List()
            .Select(disk => _diskCatalog.GetStatus(disk))
            .ToArray();
        return Page();
    }

    public IActionResult OnPostHide()
    {
        Message = _registry.Hide(LocationId)
            ? "Lokalizacja została ukryta. Folder nie został usunięty."
            : "Nie znaleziono lokalizacji.";
        Locations = _registry.List(includeHidden: true);
        Disks = _diskCatalog.List()
            .Select(disk => _diskCatalog.GetStatus(disk))
            .ToArray();
        return Page();
    }
}
