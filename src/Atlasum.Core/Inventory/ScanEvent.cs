namespace Atlasum.Core.Inventory;

public abstract record ScanEvent;

public sealed record FileDiscovered(FileRecord File) : ScanEvent;

public sealed record ScanFailed(ScanError Error) : ScanEvent;