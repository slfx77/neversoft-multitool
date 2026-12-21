// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Browse;

/// <summary>The decoded image and identity of one Save PNG action in Files.</summary>
/// <remarks>The captured pixels are independent of the current selection, zoom and channel display.</remarks>
internal sealed record FilesPngImage(DecodedImage Image, string SuggestedName, string? CompanionPath = null)
{
    /// <summary>Produces a complete PNG while protecting the physical input and any resolved companion.</summary>
    internal void Save(string target, string? originalPath, CancellationToken token) =>
        TransactionalOutputFile.WriteTransactionally(target, [originalPath, CompanionPath],
            stage => PngExporter.SavePngAsync(Image, stage, cancellationToken: token).GetAwaiter().GetResult(), token);
}
