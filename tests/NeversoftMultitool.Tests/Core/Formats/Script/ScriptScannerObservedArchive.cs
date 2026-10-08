using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Observes deferred candidate reads and retirement while preserving a real filesystem ancestry.</summary>
internal sealed class ScriptScannerObservedArchive : ArchiveFileSystemBase
{
    private readonly Dictionary<ArchiveEntry, byte[]> _payloads = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _disposalOrder;

    /// <summary>Creates an observed child whose original entry objects remain stable for its lifetime.</summary>
    internal ScriptScannerObservedArchive(string name, IArchiveFileSystem parent, List<string> disposalOrder,
        params (string Name, byte[] Data)[] files)
        : base(parent.DisplayPath + "::" + name, parent.ContainerPath, ArchiveAssetType.Pre,
            parent.NestingDepth + 1,
            files.Select(static file => new ArchiveEntry { Name = file.Name, Size = file.Data.Length }).ToArray(),
            parent)
    {
        _disposalOrder = disposalOrder;
        for (var index = 0; index < files.Length; index++)
        {
            _payloads.Add(Entries[index], files[index].Data);
        }
    }

    /// <summary>The number of candidate payload reads requested after construction.</summary>
    internal int ReadCount { get; private set; }

    /// <summary>Whether lifetime retirement has released this child.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Reads only the specified original object while recording eager or deferred materialization.</summary>
    public override byte[] ReadEntry(ArchiveEntry entry)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ReadCount++;
        return _payloads[entry];
    }

    /// <summary>Records actual child retirement so cancellation cleanup order can be asserted.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            IsDisposed = true;
            _disposalOrder.Add(DisplayPath);
        }
        base.Dispose(disposing);
    }
}
