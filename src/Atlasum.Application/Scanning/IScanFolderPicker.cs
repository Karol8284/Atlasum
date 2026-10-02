namespace Atlasum.Application.Scanning;

/// <summary>
/// Provides an optional host-native folder picker for scan sources.
/// </summary>
public interface IScanFolderPicker
{
    /// <summary>
    /// Gets whether the current host can return a filesystem path compatible with the scanner.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Gets whether the host has a previously selected folder grant that can be reused.
    /// </summary>
    bool CanReuseLastSelection { get; }

    /// <summary>
    /// Opens the native picker when the host supports it.
    /// </summary>
    Task<ScanFolderPickerResult> PickAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reuses the previously selected folder grant when the host supports that lifecycle.
    /// </summary>
    Task<ScanFolderPickerResult> ReuseLastAsync(CancellationToken cancellationToken = default);
}