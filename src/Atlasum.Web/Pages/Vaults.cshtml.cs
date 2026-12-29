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

    public IReadOnlyList<LocalVaultSummary> Vaults { get; private set; } = [];
    public LocalVaultOpenResult? OpenSession { get; private set; }
    public string? Message { get; private set; }
    public bool IsError { get; private set; }
    public string? OneTimeRecoveryToken { get; private set; }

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
    /// Locks the active browser-owned Vault session.
    /// </summary>
    public IActionResult OnPostLock()
    {
        var sessionId = GetOrCreateSessionId();
        _catalog.Lock(sessionId);
        Message = "Sesja sejfu została zablokowana.";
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
    /// Returns true when the given Vault is currently unlocked in this browser session.
    /// </summary>
    public bool IsOpenInSession(string vaultName)
    {
        return OpenSession is not null &&
               string.Equals(OpenSession.Name, vaultName, StringComparison.OrdinalIgnoreCase);
    }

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
        if (preserveOpenSession && OpenSession is not null)
        {
            return;
        }

        OpenSession = _catalog.GetOpenSession(sessionId);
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
