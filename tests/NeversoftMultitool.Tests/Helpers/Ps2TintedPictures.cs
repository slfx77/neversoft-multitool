// SPDX-License-Identifier: 0BSD

using System.Text.RegularExpressions;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>The copies of a level's pictures that carry the one color a whole adding surface is tinted with.</summary>
internal static class Ps2TintedPictures
{
    private static readonly Regex Tint = new("tint[0-9A-F]{6}_", RegexOptions.CultureInvariant);

    /// <summary>
    ///     Counts the tinted copies that come on top of the level's own pictures. A picture that is only ever drawn tinted
    ///     counts once, as itself.
    /// </summary>
    internal static int Extra(ModelDocument document)
    {
        var plain = document.Textures.Where(static texture => !Tint.IsMatch(texture.Name)).Select(Original).ToHashSet();
        return document.Textures.Where(static texture => Tint.IsMatch(texture.Name)).GroupBy(Original)
            .Sum(copies => copies.Count() - (plain.Contains(copies.Key) ? 0 : 1));
    }

    private static (string Name, ModelTextureWrap U, ModelTextureWrap V) Original(ModelTexture texture) =>
        (Tint.Replace(texture.Name, ""), texture.WrapU, texture.WrapV);
}
