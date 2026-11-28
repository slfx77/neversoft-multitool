// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>One small level-select PAK snapshot shared by all rows, with exact original poster identities.</summary>
internal sealed class PspProject8ParkArtwork
{
    private const string PackagePath = "pak/levelselect/levelselect.pak.psp";
    private static readonly uint ImageType = Key.HashLower(".img");
    private readonly PspRemixParkSources _sources;
    private readonly AssetSource? _package;
    private readonly byte[] _bytes;
    private readonly IReadOnlyList<ArchiveEntry> _entries;
    private readonly Dictionary<uint, AssetSource?> _posters = [];

    private PspProject8ParkArtwork(PspRemixParkSources sources, AssetSource? package, byte[] bytes,
        IReadOnlyList<ArchiveEntry> entries)
    {
        _sources = sources;
        _package = package;
        _bytes = bytes;
        _entries = entries;
    }

    internal static PspProject8ParkArtwork? Create(PspRemixParkSources sources, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (sources.FindFile(PackagePath) is not { } package)
            {
                return new PspProject8ParkArtwork(sources, null, [], []);
            }
            var bytes = PspRemixParkSources.ReadSmall(package, token);
            // This UI package is an ordinary resident little-endian PAK. Keeping
            // the original byte offsets requires rejecting compressed wrappers.
            if (bytes.Length < 32 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != ImageType)
            {
                return null;
            }
            var entries = PakArchive.GetFileList(bytes, sourceName: package.EntryName);
            token.ThrowIfCancellationRequested();
            return new PspProject8ParkArtwork(sources, package, bytes, entries);
        }
        catch (Exception failure) when (PspRemixParkSources.OptionalFailure(failure))
        {
            return null;
        }
    }

    /// <summary>
    ///     Finds a unique poster by its original asset checksum. Only an absent
    ///     poster uses the manifest's own loading-screen filename; ambiguity is terminal.
    ///     Poster buffers are detached once and reused across rows.
    /// </summary>
    internal AssetSource? Find(uint? posterChecksum, string? loadingScreen, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (posterChecksum is { } key)
            {
                var matches = _entries.Where(entry => entry.PakAssetChecksum == key).Take(2).ToArray();
                if (matches.Length != 0)
                {
                    if (!_posters.TryGetValue(key, out var poster))
                    {
                        poster = matches is [{ InCompanion: false, Size: >= 32 and <= 4 * 1024 * 1024 } entry] &&
                            entry.PakTypeHash == ImageType && entry.Offset >= 0 && entry.Offset <= _bytes.Length - entry.Size
                            ? new BufferedAssetSource($"{_package!.DisplayName}::{entry.FullName} [0x{key:X8}]",
                                entry.Name, _bytes.AsSpan(checked((int)entry.Offset), checked((int)entry.Size)).ToArray()) : null;
                        _posters.Add(key, poster);
                    }
                    return poster;
                }
            }
            if (string.IsNullOrEmpty(loadingScreen) || !loadingScreen.All(static value => char.IsAsciiLetterOrDigit(value) || value == '_'))
            {
                return null;
            }
            return _sources.FindFile($"images/{loadingScreen}.img.psp");
        }
        catch (Exception failure) when (PspRemixParkSources.OptionalFailure(failure))
        {
            return null;
        }
    }
}
