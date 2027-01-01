using System.Security.Cryptography;
using Atlasum.Infrastructure.Vault;
using Atlasum.Vault;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Atlasum.Web.Pages;

/// <summary>
/// Handles local Vault lifecycle inside the Web host without exposing secrets to shared Presentation.
/// </summary>
[ValidateAntiForgeryToken]
[RequestSizeLimit(MaximumMediaRequestBytes)]
public sealed class VaultsPageModel : PageModel
{
    private const string BrowserSessionCookie = "AtlasumVaultBrowserSession";
    private const long MaximumMediaRequestBytes = 20L * 1024 * 1024;
    private readonly LocalVaultCatalogService _catalog;

    /// <summary>
    /// Creates the host-owned Vault page model.
    /// </summary>
    public VaultsPageModel(LocalVaultCatalogService catalog)
    {
        _catalog = catalog;
    }

    /// <summary>
    /// Binds a Vault name only within the Web host.
    /// </summary>
    [BindProperty]
    public string? VaultName { get; set; }

    /// <summary>
    /// Binds a name for an explicitly selected existing Vault file.
    /// </summary>
    [BindProperty]
    public string? ExternalVaultName { get; set; }

    /// <summary>
    /// Binds a host-local existing Vault path selected by the Web host administrator.
    /// </summary>
    [BindProperty]
    public string? ExternalVaultPath { get; set; }

    /// <summary>
    /// Binds a password only within the current request.
    /// </summary>
    [BindProperty]
    public string? Password { get; set; }

    /// <summary>
    /// Binds the password confirmation only within the create request.
    /// </summary>
    [BindProperty]
    public string? ConfirmPassword { get; set; }

    /// <summary>
    /// Binds a recovery token only within the recovery request.
    /// </summary>
    [BindProperty]
    public string? RecoveryToken { get; set; }

    /// <summary>
    /// Binds one explicitly selected local browser file for the duration of one request.
    /// </summary>
    [BindProperty]
    public IFormFile? MediaFile { get; set; }

    /// <summary>
    /// Optional media object identifier selected for inline preview in the active session.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public Guid? PreviewMediaId { get; set; }

    /// <summary>
    /// Optional media category filter: all, image, pdf, video.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public string? MediaFilter { get; set; }

    public IReadOnlyList<LocalVaultSummary> Vaults { get; private set; } = [];
    public IReadOnlyList<LocalVaultOpenResult> OpenSessions { get; private set; } = [];
    public LocalVaultOpenResult? OpenSession { get; private set; }
    public ProjectBackupManifest ProjectManifest { get; private set; } = new();
    public IReadOnlyDictionary<Guid, AutoBackupStatus> AutoBackupStatuses { get; private set; } =
        new Dictionary<Guid, AutoBackupStatus>();
    public IReadOnlyList<MediaObject> FilteredMedia { get; private set; } = [];
    public MediaObject? SelectedMedia { get; private set; }
    public string ActiveMediaFilter { get; private set; } = "all";
    public string? Message { get; private set; }
    public bool IsError { get; private set; }
    public string? OneTimeRecoveryToken { get; private set; }

    [BindProperty]
    public string? MappingName { get; set; }

    [BindProperty]
    public string? SourceFolderPath { get; set; }

    [BindProperty]
    public string? TargetVaultPrefix { get; set; }

    [BindProperty]
    public string? ExclusionPatterns { get; set; }

    [BindProperty]
    public bool AutoBackupEnabled { get; set; }

    [BindProperty]
    public int DebounceSeconds { get; set; } = ProjectBackupMapping.DefaultDebounceSeconds;

    [BindProperty]
    public int RetentionCount { get; set; } = ProjectBackupMapping.DefaultRetentionCount;

    [BindProperty]
    public Guid MappingId { get; set; }

    [BindProperty]
    public string? RestoreDestinationDirectory { get; set; }

    [BindProperty]
    public bool RestoreOverwrite { get; set; }

    [BindProperty]
    public ulong? SnapshotGeneration { get; set; }

    [BindProperty]
    public Guid ProjectFileId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ProjectFolder { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ProjectSearch { get; set; }

    /// <summary>
    /// Loads local Vault metadata and the browser-owned open session.
    /// </summary>
    public IActionResult OnGet()
    {
        Load(GetOrCreateSessionId());
        return Page();
    }

    /// <summary>
    /// Creates an empty local Vault and shows its one-time recovery token.
    /// </summary>
    public IActionResult OnPostCreate()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            if (string.IsNullOrWhiteSpace(VaultName) ||
                string.IsNullOrEmpty(Password) ||
                string.IsNullOrEmpty(ConfirmPassword))
            {
                throw new ArgumentException("Nazwa i oba pola hasła są wymagane.");
            }

            if (!string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
            {
                throw new ArgumentException("Hasła nie są identyczne.");
            }

            var passwordChars = Password.ToCharArray();
            try
            {
                using var created = _catalog.Create(VaultName, passwordChars);
                OneTimeRecoveryToken = created.GetRecoveryToken();
                Message = $"Utworzono lokalny sejf '{VaultName}'.";
                IsError = false;
            }
            finally
            {
                Array.Clear(passwordChars);
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or VaultException
            or IOException
            or UnauthorizedAccessException)
        {
            SetError(exception);
        }
        finally
        {
            ClearSecrets();
        }

        Load(sessionId);
        return Page();
    }

    /// <summary>
    /// Registers an explicitly selected existing local Vault file.
    /// </summary>
    public IActionResult OnPostRegister()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ExternalVaultName);
            ArgumentException.ThrowIfNullOrWhiteSpace(ExternalVaultPath);
            _catalog.Register(ExternalVaultName, ExternalVaultPath);
            Message = $"Sejf '{ExternalVaultName}' został dodany do listy.";
            IsError = false;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or VaultException
            or IOException
            or UnauthorizedAccessException)
        {
            SetError(exception);
        }
        finally
        {
            ExternalVaultName = null;
            ExternalVaultPath = null;
        }

        Load(sessionId);
        return Page();
    }

    /// <summary>
    /// Removes one Vault from the host registry without deleting its file.
    /// </summary>
    public IActionResult OnPostHide()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(VaultName);
            _catalog.Hide(VaultName);
            PreviewMediaId = null;
            Message = $"Sejf '{VaultName}' został usunięty z listy. Plik Vault pozostał na dysku.";
            IsError = false;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException)
        {
            SetError(exception);
        }

        Load(sessionId);
        return Page();
    }

    /// <summary>
    /// Opens one local Vault for the browser session.
    /// </summary>
    public IActionResult OnPostOpen()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(VaultName);
            ArgumentException.ThrowIfNullOrEmpty(Password);
            var passwordChars = Password.ToCharArray();
            try
            {
                OpenSession = _catalog.Open(sessionId, VaultName, passwordChars);
                Message = $"Sejf '{VaultName}' został odblokowany dla tej sesji przeglądarki.";
                IsError = false;
            }
            finally
            {
                Array.Clear(passwordChars);
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or VaultException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            SetError(exception);
        }
        finally
        {
            ClearSecrets();
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Switches the active view to another already unlocked Vault without locking any Vault.
    /// </summary>
    public IActionResult OnPostSelect()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(VaultName);
            OpenSession = _catalog.SelectActiveVault(sessionId, VaultName);
            PreviewMediaId = null;
            Message = $"Przełączono widok na odblokowany sejf '{VaultName}'.";
            IsError = false;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            SetError(exception);
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Locks one specific unlocked Vault while keeping other unlocked Vaults open.
    /// </summary>
    public IActionResult OnPostLockSingle()
    {
        var sessionId = GetOrCreateSessionId();
        if (!string.IsNullOrWhiteSpace(VaultName))
        {
            _catalog.LockVault(sessionId, VaultName);
            PreviewMediaId = null;
            Message = $"Sejf '{VaultName}' został zablokowany.";
            IsError = false;
        }

        Load(sessionId);
        return Page();
    }

    /// <summary>
    /// Locks ALL active browser-owned Vault sessions.
    /// </summary>
    public IActionResult OnPostLock()
    {
        var sessionId = GetOrCreateSessionId();
        _catalog.Lock(sessionId);
        PreviewMediaId = null;
        Message = "Wszystkie otwarte sejfy zostały zablokowane.";
        IsError = false;
        Load(sessionId);
        return Page();
    }

    /// <summary>
    /// Creates an encrypted backup in the local Vault backup directory.
    /// </summary>
    public IActionResult OnPostBackup()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            var backupPath = _catalog.Backup(sessionId);
            Message = $"Utworzono zaszyfrowany backup: {backupPath}";
            IsError = false;
        }
        catch (Exception exception) when (
            exception is VaultException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException)
        {
            SetError(exception);
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Imports one browser-selected file into the active Vault without modifying the original.
    /// </summary>
    public async Task<IActionResult> OnPostImportMedia(CancellationToken cancellationToken)
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            if (MediaFile is null || MediaFile.Length <= 0)
            {
                throw new ArgumentException("Wybierz niepusty plik media.");
            }

            if (MediaFile.Length > MediaLimits.Intake.MaximumObjectBytes)
            {
                throw new VaultMediaException(
                    MediaFailureState.ObjectSizeLimitExceeded,
                    $"Plik przekracza limit {FormatBytes(MediaLimits.Intake.MaximumObjectBytes)}.");
            }

            await using var source = MediaFile.OpenReadStream();
            var imported = await _catalog.ImportMediaAsync(
                sessionId,
                source,
                MediaFile.Length,
                cancellationToken);
            PreviewMediaId = imported.Id;
            Message =
                $"Dodano {imported.MimeType} ({FormatBytes(imported.Length)}) do odblokowanego sejfu. " +
                "Oryginalny plik nie został zmieniony.";
            IsError = false;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or VaultException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException)
        {
            SetError(exception);
        }
        finally
        {
            MediaFile = null;
            ClearSecrets();
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Recovers one locked Vault and displays its replacement recovery token once.
    /// </summary>
    public IActionResult OnPostRecover()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(VaultName);
            ArgumentException.ThrowIfNullOrWhiteSpace(RecoveryToken);
            ArgumentException.ThrowIfNullOrEmpty(Password);
            var passwordChars = Password.ToCharArray();
            try
            {
                using var recovery = _catalog.Recover(
                    VaultName,
                    RecoveryToken,
                    passwordChars);
                OneTimeRecoveryToken = recovery.GetRecoveryToken();
                Message = $"Hasło sejfu '{VaultName}' zostało zrotowane. Zachowaj nowy recovery token.";
                IsError = false;
            }
            finally
            {
                Array.Clear(passwordChars);
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or VaultException
            or IOException
            or UnauthorizedAccessException)
        {
            SetError(exception);
        }
        finally
        {
            ClearSecrets();
        }

        Load(sessionId);
        return Page();
    }

    /// <summary>
    /// Creates or updates a project folder mapping inside the unlocked Vault.
    /// </summary>
    public IActionResult OnPostSaveMapping()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(MappingName);
            ArgumentException.ThrowIfNullOrWhiteSpace(SourceFolderPath);
            ArgumentException.ThrowIfNullOrWhiteSpace(TargetVaultPrefix);

            var exclusions = string.IsNullOrWhiteSpace(ExclusionPatterns)
                ? ProjectBackupMapping.DefaultExclusions
                : ExclusionPatterns
                    .Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToArray();

            var mapping = new ProjectBackupMapping(
                MappingId == Guid.Empty ? Guid.NewGuid() : MappingId,
                MappingName.Trim(),
                SourceFolderPath.Trim(),
                TargetVaultPrefix.Trim(),
                exclusions,
                AutoBackupEnabled: AutoBackupEnabled,
                DebounceSeconds: Math.Clamp(DebounceSeconds, 1, 3600),
                RetentionCount: Math.Clamp(RetentionCount, 1, 100));

            _catalog.SaveProjectMapping(sessionId, mapping);
            Message = $"Zapisano mapowanie '{mapping.Name}' ({mapping.TargetVaultPrefix}).";
            IsError = false;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException
            or VaultException
            or IOException
            or UnauthorizedAccessException)
        {
            SetError(exception);
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Removes a project folder mapping while keeping retained snapshot history intact.
    /// </summary>
    public IActionResult OnPostRemoveMapping()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            _catalog.RemoveProjectMapping(sessionId, MappingId);
            Message = "Usunięto mapowanie folderu (historia snapshotów została zachowana).";
            IsError = false;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException
            or VaultException)
        {
            SetError(exception);
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Runs an immediate incremental read-only snapshot for the selected mapping.
    /// </summary>
    public IActionResult OnPostRunSnapshot()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            var report = _catalog.RunProjectSnapshot(sessionId, MappingId);
            Message = report.Errors.Count > 0
                ? $"Kopia niekompletna: pominięto {report.Errors.Count} plików."
                : $"Snapshot #{report.Generation} ({report.TargetVaultPrefix}): " +
                  $"dodano {report.AddedCount}, zaktualizowano {report.UpdatedCount}, " +
                  $"bez zmian {report.UnchangedCount}, usunięto {report.RemovedCount}, " +
                  $"wykluczono {report.ExcludedCount}, błędy 0.";
            IsError = report.Errors.Count > 0;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or KeyNotFoundException
            or DirectoryNotFoundException
            or InvalidOperationException
            or VaultException
            or IOException
            or UnauthorizedAccessException)
        {
            SetError(exception);
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Resumes snapshot history cleanup after an explicit user confirmation.
    /// </summary>
    public IActionResult OnPostResumeRetention()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            _catalog.ResumeProjectRetention(sessionId, MappingId);
            Message = "Wznowiono porządkowanie historii.";
            IsError = false;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or KeyNotFoundException
            or InvalidOperationException
            or VaultException
            or IOException)
        {
            SetError(exception);
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Restores files under a logical prefix or retained generation into a target folder.
    /// </summary>
    public IActionResult OnPostRestoreSnapshot()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(TargetVaultPrefix);
            ArgumentException.ThrowIfNullOrWhiteSpace(RestoreDestinationDirectory);

            var report = _catalog.RestoreProjectSnapshot(
                sessionId,
                TargetVaultPrefix.Trim(),
                RestoreDestinationDirectory.Trim(),
                RestoreOverwrite,
                SnapshotGeneration);
            Message =
                $"Przywrócono {report.RestoredCount} plików do '{report.DestinationDirectory}' " +
                $"(pominięto {report.SkippedCount}, błędy {report.Errors.Count}).";
            IsError = report.Errors.Count > 0;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or KeyNotFoundException
            or InvalidOperationException
            or VaultException
            or IOException
            or UnauthorizedAccessException)
        {
            SetError(exception);
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Removes one project file from the current Vault index while preserving retained snapshot history.
    /// </summary>
    public IActionResult OnPostDeleteProjectFile()
    {
        var sessionId = GetOrCreateSessionId();
        try
        {
            _catalog.DeleteProjectFile(sessionId, ProjectFileId);
            Message = "Usunięto plik z bieżącego indeksu sejfu (starsze generacje w historii snapshotów zostały zachowane).";
            IsError = false;
        }
        catch (Exception exception) when (
            exception is KeyNotFoundException
            or InvalidOperationException
            or VaultException)
        {
            SetError(exception);
        }

        Load(sessionId, preserveOpenSession: true);
        return Page();
    }

    /// <summary>
    /// Returns visible project files for the current folder or search filter.
    /// </summary>
    public IReadOnlyList<ProjectFileRecord> GetVisibleProjectFiles()
    {
        if (!string.IsNullOrWhiteSpace(ProjectSearch))
        {
            var term = ProjectSearch.Trim();
            return ProjectManifest.Files
                .Where(file => file.LogicalPath.Contains(term, StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => file.LogicalPath, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        var prefix = ProjectFolder?.Trim().Trim('/') ?? string.Empty;
        var prefixWithSlash = string.IsNullOrEmpty(prefix) ? string.Empty : prefix + "/";
        return ProjectManifest.Files
            .Where(file =>
            {
                if (!file.LogicalPath.StartsWith(prefixWithSlash, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var remainder = file.LogicalPath[prefixWithSlash.Length..];
                return !remainder.Contains('/');
            })
            .OrderBy(file => file.LogicalPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Returns immediate child folders for the current project folder prefix.
    /// </summary>
    public IReadOnlyList<(string Name, string Prefix, int FileCount)> GetProjectChildFolders()
    {
        var prefix = ProjectFolder?.Trim().Trim('/') ?? string.Empty;
        var prefixWithSlash = string.IsNullOrEmpty(prefix) ? string.Empty : prefix + "/";
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in ProjectManifest.Files)
        {
            if (!file.LogicalPath.StartsWith(prefixWithSlash, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var remainder = file.LogicalPath[prefixWithSlash.Length..];
            var slashIndex = remainder.IndexOf('/');
            if (slashIndex <= 0)
            {
                continue;
            }

            var childName = remainder[..slashIndex];
            counts[childName] = counts.TryGetValue(childName, out var count) ? count + 1 : 1;
        }

        return counts
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => (pair.Key, string.IsNullOrEmpty(prefix) ? pair.Key : $"{prefix}/{pair.Key}", pair.Value))
            .ToArray();
    }

    /// <summary>
    /// Returns true when the given Vault is currently unlocked in this browser session.
    /// </summary>
    public bool IsOpenInSession(string vaultName)
    {
        return OpenSessions.Any(item =>
            string.Equals(item.Name, vaultName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns true when the given Vault is currently selected in the active detail panel.
    /// </summary>
    public bool IsActiveView(string vaultName)
    {
        return OpenSession is not null &&
               string.Equals(OpenSession.Name, vaultName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Classifies a verified media MIME type into a UI preview category.
    /// </summary>
    public string GetMediaCategory(string mimeType)
    {
        if (mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return "image";
        }

        if (string.Equals(mimeType, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            return "pdf";
        }

        if (mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            return "video";
        }

        return "other";
    }

    /// <summary>
    /// Returns a Polish display label for a verified media MIME type.
    /// </summary>
    public string GetMediaCategoryLabel(string mimeType)
    {
        return GetMediaCategory(mimeType) switch
        {
            "image" => "Obraz",
            "pdf" => "PDF",
            "video" => "Wideo",
            _ => "Plik"
        };
    }

    /// <summary>
    /// Counts media objects in the active session matching a category (or all).
    /// </summary>
    public int CountMediaByCategory(string category)
    {
        if (OpenSession is null)
        {
            return 0;
        }

        return string.Equals(category, "all", StringComparison.OrdinalIgnoreCase)
            ? OpenSession.Media.Count
            : OpenSession.Media.Count(item =>
                string.Equals(GetMediaCategory(item.MimeType), category, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns the host-controlled inline preview stream URL for a media object.
    /// </summary>
    public string GetMediaPreviewUrl(Guid mediaId) => $"/vault/media/{mediaId:D}";

    /// <summary>
    /// Returns the host-controlled attachment download URL for a media object.
    /// </summary>
    public string GetMediaDownloadUrl(Guid mediaId) => $"/vault/media/{mediaId:D}?download=true";

    /// <summary>
    /// Formats bytes for the local Vault list.
    /// </summary>
    public string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return $"{value:0.##} {units[index]}";
    }

    private void Load(string sessionId, bool preserveOpenSession = false)
    {
        Vaults = _catalog.List();
        OpenSessions = _catalog.GetOpenSessions(sessionId);
        if (!preserveOpenSession || OpenSession is null)
        {
            OpenSession = _catalog.GetOpenSession(sessionId);
        }

        ActiveMediaFilter = NormalizeFilter(MediaFilter);
        if (OpenSession is null)
        {
            FilteredMedia = [];
            SelectedMedia = null;
            ProjectManifest = new ProjectBackupManifest();
            AutoBackupStatuses = new Dictionary<Guid, AutoBackupStatus>();
            return;
        }

        ProjectManifest = _catalog.GetProjectManifest(sessionId);
        AutoBackupStatuses = _catalog.GetAutoBackupStatuses(sessionId);

        FilteredMedia = ActiveMediaFilter == "all"
            ? OpenSession.Media
            : OpenSession.Media
                .Where(item => string.Equals(GetMediaCategory(item.MimeType), ActiveMediaFilter, StringComparison.OrdinalIgnoreCase))
                .ToArray();

        SelectedMedia = PreviewMediaId is Guid requestedId
            ? OpenSession.Media.FirstOrDefault(item => item.Id == requestedId)
            : null;
    }

    private static string NormalizeFilter(string? filter)
    {
        return filter?.Trim().ToLowerInvariant() switch
        {
            "image" => "image",
            "pdf" => "pdf",
            "video" => "video",
            _ => "all"
        };
    }

    private string GetOrCreateSessionId()
    {
        var sessionId = Request.Cookies[BrowserSessionCookie];
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            return sessionId;
        }

        sessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Response.Cookies.Append(
            BrowserSessionCookie,
            sessionId,
            new CookieOptions
            {
                HttpOnly = true,
                IsEssential = true,
                SameSite = SameSiteMode.Strict,
                Secure = Request.IsHttps,
                MaxAge = TimeSpan.FromHours(1)
            });
        return sessionId;
    }

    private void ClearSecrets()
    {
        VaultName = null;
        Password = null;
        ConfirmPassword = null;
        RecoveryToken = null;
    }

    private void SetError(Exception exception)
    {
        Message = exception.Message;
        IsError = true;
    }
}
