namespace Atlasum.Core.Inventory;

public sealed record ScanError(
    string Path,
    string ErrorType,
    string Message);