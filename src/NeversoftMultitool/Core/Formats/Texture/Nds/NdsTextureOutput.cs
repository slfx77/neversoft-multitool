using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Texture.Nds;

/// <summary>Writes validated DS bank records using their original order and texture identifiers.</summary>
internal static class NdsTextureOutput
{
    /// <summary>Names a PNG using the bank stem, original record index and companion identifier.</summary>
    internal static string GetFileName(string stem, int index, uint pixelId) => $"{stem}_{index:D3}_{pixelId:x8}.png";

    /// <summary>Decodes and writes one texture at a time without retaining the borrowed texel reader.</summary>
    /// <param name="textures">The validated bank, whose record indexes are preserved in output names.</param>
    /// <param name="readTexels">Reads a record's original companion, or returns null when it is missing.</param>
    /// <param name="outputDirectory">The caller-created output directory.</param>
    /// <param name="stem">The caller's established bank stem; existing matching outputs are overwritten.</param>
    /// <param name="skipUnsupported">Whether malformed or unsupported records are counted and skipped instead of thrown.</param>
    /// <param name="onWritten">Optional reporting after a PNG is written and counted.</param>
    /// <param name="onSkipped">Optional reporting after a recoverable record failure is counted.</param>
    /// <returns>The completed, missing and unsupported record counts for this bank.</returns>
    /// <exception cref="InvalidDataException">A record cannot be decoded and skipping is disabled.</exception>
    /// <exception cref="EndOfStreamException">A companion is truncated and skipping is disabled.</exception>
    /// <exception cref="IOException">An unrecoverable companion read or output write fails.</exception>
    /// <remarks>Cancellation remains at the caller's existing bank boundary. Callers retain source ownership.</remarks>
    internal static NdsTextureOutputResult WritePngs(
        IReadOnlyList<NdsTextureEntry> textures,
        Func<uint, byte[]?> readTexels,
        string outputDirectory,
        string stem,
        bool skipUnsupported = false,
        Action<NdsTextureEntry, string>? onWritten = null,
        Action<NdsTextureEntry, Exception>? onSkipped = null)
    {
        var written = 0;
        var missing = 0;
        var unsupported = 0;
        for (var index = 0; index < textures.Count; index++)
        {
            var texture = textures[index];
            try
            {
                var texels = readTexels(texture.PixelId);
                if (texels == null)
                {
                    missing++;
                    continue;
                }

                var rgba = NdsTextureDecoder.Decode(texture, texels);
                var path = Path.Combine(outputDirectory, GetFileName(stem, index, texture.PixelId));
                ImageWriter.WritePng(path, texture.Width, texture.Height, rgba);
                written++;
                onWritten?.Invoke(texture, path);
            }
            catch (Exception ex) when (skipUnsupported && ex is InvalidDataException or EndOfStreamException)
            {
                unsupported++;
                onSkipped?.Invoke(texture, ex);
            }
        }

        return new(written, missing, unsupported);
    }
}
