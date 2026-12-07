// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool;

/// <summary>The parts of a tile's cache recipe that name how a PlayStation model's still picture is made.</summary>
internal static class PsxThumbnailRecipe
{
    private const string Figure =
        "nmt-psx-character-still-v2;unlit-without-lit-face;abr-1-3;part-masks;viewer-idle-frame0;figure;whole-figure;studio;matte";

    private const string PropSuper =
        "nmt-psx-prop-super-still-v1;unlit-without-lit-face;abr-1-3;part-masks;rest;isometric;transparent";

    private const string MenuChoice = ";menu-choice-v1";

    /// <summary>
    ///     The recipe of a still PlayStation character: a figure is pictured whole like a portrait, at the start of the
    ///     clip it stands in when the parse gave it one; any other super, such as a turret, is pictured like a static
    ///     prop from the side its file faces.
    /// </summary>
    /// <param name="prepared">The prepared still character.</param>
    /// <returns>The recipe that replaces the static one.</returns>
    internal static string ForStillCharacter(MeshPreviewResult prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        return prepared.HasPsxFigure ? Figure : PropSuper + (prepared.FacesPositiveZ ? ";front:+Z" : ";front:-Z");
    }

    /// <summary>
    ///     What the Spider-Man shell.bin beside a file decided for its picture: the one model a menu file draws, and for
    ///     a file whose tables were read, the viewer's light rule, the types it lights whatever their faces and the
    ///     clip the figure stands in.
    /// </summary>
    /// <param name="prepared">The prepared model.</param>
    /// <param name="fileName">The model file's name, such as <c>henchman.psx</c>.</param>
    /// <returns>The text to add to the recipe; empty for a model no shell.bin table applies to.</returns>
    internal static string SourceSuffix(MeshPreviewResult prepared, string fileName)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(fileName);
        var suffix = string.Empty;
        if (prepared.SourceDocument is not { } document)
        {
            return suffix;
        }

        if (document.VisibilityGroups.Any(static group => group.Source == ModelVisibilityGroupSource.MenuModelChoice))
        {
            suffix += MenuChoice;
        }

        if (document.NativeSource is PsxNativeSource { SpiderManShell: { } shell })
        {
            var pose = prepared.HasPsxRestPose ? PsxSpiderManIdlePose.ChooseClip(shell, fileName) : null;
            var alwaysLit = string.Join("+",
                shell.ViewerAlwaysLitTypes.Select(static type => type.ToString(CultureInfo.InvariantCulture)));
            suffix += $";spiderman-shell:lit-rule={shell.ViewerLightsOnlyFiguresWithALitFace},lit-always={alwaysLit}," +
                      $"pose={pose?.ToString(CultureInfo.InvariantCulture) ?? "rest"}";
        }

        return suffix;
    }
}
