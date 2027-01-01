namespace Atlasum.Core.Inventory;

/// <summary>
/// Opens one existing local media file through the host operating system.
/// </summary>
public interface ILocalMediaOpener
{
    void Open(string absolutePath);
}
