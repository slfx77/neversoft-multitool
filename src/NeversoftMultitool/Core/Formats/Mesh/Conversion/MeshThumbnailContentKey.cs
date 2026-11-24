using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class MeshThumbnailContentKey
{
    private static readonly UTF8Encoding Encoding = new(false, true);
    private static readonly ConditionalWeakTable<FileArchiveFileSystem, byte[]> CartridgeDigests = new();

    /// <summary>A DS level uses several GOB entries and the parent cartridge's code and overlays.
    /// All are covered by one streamed digest per open cartridge, shared by its level tiles.</summary>
    internal static async Task<ThumbnailCacheKey?> ForNdsLevelAsync(AssetSource source, AssetReference reference,
        string recipe, int pixels, CancellationToken token)
    {
        if (source is not ArchiveAssetSource { Backend.FileSystem.Parent: FileArchiveFileSystem { Type: ArchiveAssetType.Nds } cart })
            return null;

        if (!CartridgeDigests.TryGetValue(cart, out var digest))
        {
            using var input = cart.OpenPrimaryRead();
            var calculated = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
            digest = CartridgeDigests.GetValue(cart, _ => calculated);
        }
        return Create(reference, source.EntryName, recipe, pixels, digest, token);
    }

    /// <summary>Encodes the original occurrence and its captured content using the existing tile cache layout.</summary>
    internal static ThumbnailCacheKey? Create(AssetReference reference, string entryName, string recipe,
        int pixels, byte[] digest, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string[] fields = ["nmt-ddm-same-read-v1", reference.SourceId, reference.Path,
            reference.OccurrenceId ?? "", entryName, recipe];
        try
        {
            long length = 64;
            foreach (var field in fields) length += 5L + Encoding.GetByteCount(field);
            if (length > ThumbnailCacheKey.MaximumIdentityBytes) return null;

            using var stream = new MemoryStream((int)length);
            using (var writer = new BinaryWriter(stream, Encoding, leaveOpen: true))
            {
                foreach (var field in fields) writer.Write(field);
                writer.Write(pixels);
                writer.Write(digest);
            }
            return new ThumbnailCacheKey(stream.GetBuffer().AsSpan(0, checked((int)stream.Length)));
        }
        catch (EncoderFallbackException) { return null; }
    }
}
