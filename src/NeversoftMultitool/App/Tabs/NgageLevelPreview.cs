// SPDX-License-Identifier: 0BSD
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>
///     Prepares a registered N-Gage level region through its own route, which draws the opaque faces as
///     the port's software GPU draws them (<see cref="Rendering.NgageLevelSceneRoute" />).
/// </summary>
/// <remarks>
///     The viewport and stills share the scene admitted by the PS1 v4 adapter. A declined interactive level uses
///     the compatibility view. Stills can fall back to the PS1 route and report that choice in Not drawn.
/// </remarks>
internal static class NgageLevelPreview
{
    /// <summary>Per gallery row's source, whether its trigger script registers it; read once and held in memory.</summary>
    private static readonly ConditionalWeakTable<AssetSource, StrongBox<bool>> Registered = new();

    /// <summary>Whether a parsed PS1 level is a region an N-Gage trigger script registers.</summary>
    /// <param name="entry">The gallery row.</param>
    /// <param name="revision">The parsed file's PSX revision.</param>
    /// <param name="token">Cancels reading the trigger script.</param>
    /// <returns>True for a PSX v4 level region of the N-Gage port.</returns>
    /// <remarks>
    ///     The trigger script is read at most once per row's source, the first time one of its pictures is prepared; the
    ///     answer stays in memory for as long as the row's source does, and nothing is written to disk.
    /// </remarks>
    internal static bool IsCandidate(MeshFileEntry entry, ushort revision, CancellationToken token)
    {
        if (!entry.IsPsx || !entry.IsLevelContent || revision != 4)
        {
            return false;
        }

        if (!Registered.TryGetValue(entry.Source, out var registered))
        {
            registered = new StrongBox<bool>(NgageStartupScene.IsRegisteredRegion(entry.Source, token));
            Registered.AddOrUpdate(entry.Source, registered);
        }

        return registered.Value;
    }

    /// <summary>Prepares the picture, or says why the N-Gage route cannot draw the level.</summary>
    /// <param name="entry">The gallery row.</param>
    /// <param name="document">The parsed level.</param>
    /// <param name="groups">Its visibility groups.</param>
    /// <param name="drawn">The part of the level the native view draws (<see cref="PsxNativeSceneSubset" />).</param>
    /// <param name="scene">The scene the PS1 v4 adapter admitted from <paramref name="drawn" />.</param>
    /// <param name="subsetNotDrawn">What the subset leaves out, by name.</param>
    /// <param name="declined">Why the route cannot draw the level, or null.</param>
    /// <param name="token">Cancels building the face records.</param>
    /// <returns>The prepared picture, or null.</returns>
    internal static MeshPreviewResult? TryPrepare(MeshFileEntry entry, ModelDocument document,
        IReadOnlyList<ModelVisibilityGroup> groups, ModelDocument drawn, SharedModelDocument scene,
        IReadOnlyList<string> subsetNotDrawn, out string? declined, CancellationToken token)
    {
        if (NgageLevelFaces.TryCreate(drawn, scene, out declined, token) is not { } faces)
        {
            return null;
        }

        var backdrop = NgageLevelFaces.Backdrop(scene);
        var ordering = PsxSceneOrdering.TryCreate(drawn, out var orderingReason, token, forNgage: true);
        var notDrawn = new List<string>(subsetNotDrawn);
        notDrawn.AddRange(faces.NotDrawn);
        if (ordering is null)
        {
            notDrawn.Add("Ordering: depth decides what covers what because " + orderingReason);
        }
        else
        {
            notDrawn.AddRange(ordering.Notes);
            notDrawn.Add("Ordering: opaque faces beyond the retail table's reach use extra overview depth buckets.");
            if (drawn.NativeSource is PsxNativeSource native &&
                native.NodeMembership.Ranges.Any(static range => range.Pass != PsxNodePass.Geometry))
            {
                notDrawn.Add("Ordering: entity submission order is estimated from authored placements.");
            }
        }
        return new MeshPreviewResult(null, document.TriangleCount, groups, null,
            $"{entry.FormatDisplay} | {document.TriangleCount:N0} triangles")
        {
            SharedScene = scene,
            SourceDocument = document,
            DrawRouteFactory = () => new Rendering.NgageLevelSceneRoute(scene, faces, ordering),
            IsNgageLevel = true,
            HasNgageOrdering = ordering is not null,
            // The port's frame buffer holds 4-bit channels, shown as c4 << 4; the route writes those bytes.
            ColorDomain = NativeSceneColorDomain.DisplaySrgbOpaque,
            // One picture stands on the level's clear, as the port's frame does, or gets a transparent background.
            MatteStillPictures = backdrop is null,
            Backdrop = backdrop,
            NotDrawn = notDrawn
        };
    }
}
