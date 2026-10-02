using Atlasum.Application.Scanning;

namespace Atlasum.Web;

/// <summary>
/// Represents the browser host, where a native local folder picker is unavailable.
/// </summary>
public sealed class UnsupportedScanFolderPicker : IScanFolderPicker
{
    /// <inheritdoc />
    public bool IsAvailable => false;

    /// <inheritdoc />
    public bool CanReuseLastSelection => false;

    /// <inheritdoc />
    public Task<ScanFolderPickerResult> PickAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new ScanFolderPickerResult(
            ScanFolderPickerStatus.Unsupported,
            null,
            "Przeglądarka nie udostępnia natywnego wyboru folderu. Wpisz ścieżkę ręcznie."));
    }

    /// <inheritdoc />
    public Task<ScanFolderPickerResult> ReuseLastAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new ScanFolderPickerResult(
            ScanFolderPickerStatus.Unsupported,
            null,
            "Przeglądarka nie przechowuje natywnych uprawnień do folderów. Wpisz ścieżkę ręcznie."));
    }
}