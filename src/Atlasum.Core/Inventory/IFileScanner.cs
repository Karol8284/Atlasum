using System.Collections.Generic;

namespace Atlasum.Core.Inventory;

public interface IFileScanner
{
    IEnumerable<ScanEvent> Scan(
        string rootPath,
        ScanOptions? options = null,
        CancellationToken cancellationToken = default);
}