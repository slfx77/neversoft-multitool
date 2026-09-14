using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     Disk-backed archive filesystem. Reads go through
///     <see cref="RandomAccess" /> on a single shared handle — positionless and
///     thread-safe, with no whole-file buffering, so multi-gigabyte WADs open
///     without the 2 GB <c>File.ReadAllBytes</c> cap the old backend had.
/// </summary>
public sealed class FileArchiveFileSystem : ArchiveFileSystemBase
{
    private readonly SafeFileHandle? _companionHandle;
    private readonly long _companionLength;
    private readonly SafeFileHandle _handle;
    private readonly long _length;

    internal FileArchiveFileSystem(
        string path, ArchiveAssetType type, IReadOnlyList<ArchiveEntry> entries, string? companionPath)
        : base(Path.GetFileName(path), path, type, 0, entries, null)
    {
        var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        SafeFileHandle? companionHandle = null;
        try
        {
            var length = RandomAccess.GetLength(handle);
            long companionLength = 0;

            // GC ships 32-byte 0xAB/0xCD stub .mpk.ngc files next to self-contained
            // archives — those don't count as real companion data.
            if (companionPath != null && File.Exists(companionPath) && new FileInfo(companionPath).Length > 32)
            {
                companionHandle = File.OpenHandle(
                    companionPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
                companionLength = RandomAccess.GetLength(companionHandle);
            }

            _handle = handle;
            _length = length;
            _companionHandle = companionHandle;
            _companionLength = companionLength;
        }
        catch
        {
            companionHandle?.Dispose();
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Reads and decodes one entry with the existing integer-sized byte-array limit.</summary>
    /// <param name="entry">The exact table occurrence to read.</param>
    /// <returns>The original decoded or uncompressed entry bytes.</returns>
    /// <exception cref="InvalidDataException">The entry exceeds the byte-array limit, references unavailable data or lies outside its container.</exception>
    /// <exception cref="EndOfStreamException">The underlying container ends before the validated range.</exception>
    public override byte[] ReadEntry(ArchiveEntry entry)
    {
        if (entry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: entry size {entry.Size} exceeds the 2 GB per-entry limit.");
        }

        ValidateStoredEntry(entry);
        var storedSize = checked((int)ArchiveEntryDecoder.GetStoredSize(Type, entry));
        var (handle, position) = ResolveStoredRange(entry, storedSize);
        var stored = new byte[storedSize];
        var read = 0;
        while (read < storedSize)
        {
            var n = RandomAccess.Read(handle, stored.AsSpan(read), position + read);
            if (n == 0)
            {
                throw new EndOfStreamException($"{DisplayPath}::{entry.FullName}: unexpected end of container.");
            }

            read += n;
        }

        return ArchiveEntryDecoder.Decode(Type, entry, stored);
    }

    /// <summary>Opens raw entries as bounded ranges of the retained container handle, falling back to existing decompression when needed.</summary>
    /// <param name="entry">The original table occurrence, including companion flags and offsets.</param>
    /// <param name="cancellationToken">Cancels opening; subsequent asynchronous reads accept their own token.</param>
    /// <returns>A caller-disposed stream with an independent cursor. Compressed and non-file fallbacks remain materialized.</returns>
    /// <remarks>The caller keeps the filesystem and its source lease alive until the stream is disposed. No handle is reopened or transferred.</remarks>
    /// <exception cref="InvalidDataException">The entry references unavailable data or lies outside its container.</exception>
    /// <exception cref="OperationCanceledException">Opening was canceled.</exception>
    public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ArchiveEntryDecoder.RequiresDecoding(Type, entry))
        {
            return base.OpenRead(entry, cancellationToken);
        }

        ValidateStoredEntry(entry);
        var storedSize = ArchiveEntryDecoder.GetStoredSize(Type, entry);
        var (handle, position) = ResolveStoredRange(entry, storedSize);
        cancellationToken.ThrowIfCancellationRequested();
        return new ReadOnlyFileRangeStream(handle, position, storedSize);
    }

    /// <summary>Rejects THUG-era WAD references to loose files before reading the stored range.</summary>
    /// <param name="entry">The original entry with its type-specific flag and directory.</param>
    /// <exception cref="InvalidDataException">The entry's data is outside the WAD.</exception>
    private void ValidateStoredEntry(ArchiveEntry entry)
    {
        if (Type == ArchiveAssetType.Wad && entry.IsCompressed && !string.IsNullOrEmpty(entry.Directory))
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: NO_WAD entry (data ships as a loose file, not in the WAD).");
        }
    }

    /// <summary>Resolves one complete main or companion range using the archive's existing offset rules.</summary>
    /// <param name="entry">The original entry, without resolving a possibly duplicated name.</param>
    /// <param name="storedSize">The type-specific on-disk byte count.</param>
    /// <returns>The borrowed handle and absolute offset; a range never spans two files.</returns>
    /// <exception cref="InvalidDataException">A required companion is missing or the whole range is invalid.</exception>
    private (SafeFileHandle Handle, long Position) ResolveStoredRange(ArchiveEntry entry, long storedSize)
    {

        // PAK: companion-resident entries carry raw .pab/.mpk offsets; LE entries
        // whose resolved position runs past the pak continue into the .pab at
        // (resolved − pak length) — the same rules PakArchive.ExtractFiles applies.
        var handle = _handle;
        var position = entry.Offset;
        var sourceLength = _length;
        if (Type == ArchiveAssetType.Pak)
        {
            if (entry.InCompanion)
            {
                handle = _companionHandle
                         ?? throw new InvalidDataException(
                             $"{DisplayPath}::{entry.FullName}: companion-resident entry but no data file found.");
                sourceLength = _companionLength;
            }
            else if (!IsRangeWithin(position, storedSize, _length) && _companionHandle != null)
            {
                handle = _companionHandle;
                position -= _length;
                sourceLength = _companionLength;
            }
        }

        if (!IsRangeWithin(position, storedSize, sourceLength))
        {
            throw new InvalidDataException(
                $"{DisplayPath}::{entry.FullName}: data range starting at {position} with length {storedSize} " +
                $"is outside the container (length {sourceLength}).");
        }

        return (handle, position);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _handle.Dispose();
            _companionHandle?.Dispose();
        }

        base.Dispose(disposing);
    }
}
