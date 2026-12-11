// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool;

/// <summary>The parts of a tile's cache recipe that name how a PlayStation model's still picture is made.</summary>
internal static class PsxThumbnailRecipe
{
    private const string FigureStill =
        "nmt-psx-character-still-v2;unlit-without-lit-face;abr-1-3;part-masks;viewer-idle-frame0;figure;";

    private const string WholeFigure = FigureStill + "whole-figure;studio;matte";

    private const string HeadCrop = "head-crop-v2";

    private const string PropSuper =
        "nmt-psx-prop-super-still-v1;unlit-without-lit-face;abr-1-3;part-masks;rest;isometric;transparent";

    private const string MenuChoice = ";menu-choice-v1";

    /// <summary>
    ///     The recipe of a still PlayStation character: a figure is pictured like a portrait, at the start of the clip
    ///     it stands in when the parse gave it one, cropped to its face and upper shoulders when its file names a head
    ///     part the import draws, or names its hips but no head so that the shared head rule finds one, and whole
    ///     otherwise; any other super, such as a turret, is pictured like a static prop from the side its file faces.
    /// </summary>
    /// <param name="prepared">The prepared still character.</param>
    /// <param name="figure">
    ///     The framer of a figure's tile (<see cref="MeshPreviewResult.HasPsxFigure" />), or null for any other super.
    /// </param>
    /// <returns>The recipe that replaces the static one.</returns>
    /// <remarks>
    ///     The head crop is named from the prepared model alone: its head parts, or <c>found</c> for a head the shared
    ///     rule finds, its rest front and the version of the shared head rule. What a capture measured never enters the
    ///     recipe, so one model has one recipe. Version 2 of the crop passes the file's hierarchy to the shared rule and
    ///     asks it to find a head.
    /// </remarks>
    internal static string ForStillCharacter(MeshPreviewResult prepared, PsxFigurePortrait? figure)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (!prepared.HasPsxFigure)
        {
            return PropSuper + (prepared.FacesPositiveZ ? ";front:+Z" : ";front:-Z");
        }

        if (figure is null || (figure.HeadParts.Count == 0 && !figure.FindsHead))
        {
            return WholeFigure;
        }

        var parts = figure.HeadParts.Count == 0
            ? "found"
            : string.Join("+", figure.HeadParts.Select(static part => part.ToString(CultureInfo.InvariantCulture)));
        var front = figure.RestFront.Z > 0 ? "+Z" : "-Z";
        return $"{FigureStill}{HeadCrop};parts={parts};rest-front:{front};{PortraitHeadNode.RecipeVersion};studio;matte";
    }

    /// <summary>
    ///     Identifies the Shared GPU route, a menu model choice and the source-backed lighting and pose rules
    ///     used by the still picture.
    /// </summary>
    /// <param name="prepared">The prepared model.</param>
    /// <param name="fileName">The model file's name, such as <c>henchman.psx</c>.</param>
    /// <returns>The renderer and source choices to add to the tile's cache recipe.</returns>
    internal static string SourceSuffix(MeshPreviewResult prepared, string fileName)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(fileName);
        var suffix = string.Empty;
        if (prepared.SourceDocument is not { } document)
        {
            return suffix;
        }

        if (prepared.SharedScene?.Materials.Any(static material => material.Source?.Ps1Gpu is not null) == true)
        {
            // Keep tiles from the legacy PS1 route out of the Shared GPU route's cache entry.
            suffix += ";ps1-gpu-route-v1";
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
