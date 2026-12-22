// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies the prepared THUG2 Levels preview, including its independently textured camera-relative sky.</summary>
/// <remarks>
/// This is the existing portable material projection, not a reinterpretation of raw Xbox passes. Prepared PNGs,
/// portable vertex colors and alpha modes are authoritative; raw effects remain in the retained NMT source document.
/// Native callers use the ordinary linear-light program and encoded display blending for reachable Blend materials.
/// The caller must retain an opaque backing and must not add a raw-source draw schedule to this projection.
/// </remarks>
internal static class Thug2XbxParkSceneAdapter
{
    internal const string SourceFormat = "THUG2 park";

    /// <summary>Copies a complete supported main/sky document without reading, acquiring or retaining its input sources.</summary>
    /// <param name="document">The stable prepared composition; the caller owns its source lifetime.</param>
    /// <param name="sourceIdentity">The exact retained source occurrence, independent of its display name.</param>
    /// <param name="scene">The complete owned snapshot, or null after capability refusal.</param>
    /// <param name="reason">The unrepresented prepared behavior requiring the compatibility viewer.</param>
    /// <param name="token">Cancels admission and copying before result publication.</param>
    /// <returns>Whether the entire visible prepared scene has an equivalent native representation.</returns>
    /// <exception cref="ArgumentNullException">The document is null.</exception>
    /// <exception cref="ArgumentException">The identity is empty.</exception>
    /// <exception cref="InvalidDataException">The prepared graph or geometry has invalid index domains.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled.</exception>
    /// <remarks>Time and owned space are linear in graph, geometry and encoded image bytes; no provider work occurs.</remarks>
    internal static bool TryAdapt(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        token.ThrowIfCancellationRequested();
        scene = null;
        var compositions = document.NativeMetadata.OfType<Thug2XbxLevelCompositionMetadata>().ToArray();
        if (document.SourceKind != ModelSourceKind.XbxScene || document.NativeSource is not XbxSceneNativeSource
            || compositions.Length != 1 || !KnownComposition(compositions[0]))
        {
            reason = "A complete authored THUG2 main/sky composition is required.";
            return false;
        }
        return PreparedXbxParkSceneAdapter.TryAdapt(document, sourceIdentity, SourceFormat, compositions[0], null,
            out scene, out reason, token);
    }

    /// <summary>Accepts only the composition identities authored by the existing manifest-backed composer.</summary>
    /// <param name="value">The retained composition declaration.</param>
    /// <returns>Whether its layout and build label form an existing composer profile.</returns>
    private static bool KnownComposition(Thug2XbxLevelCompositionMetadata value) =>
        (value.SourceLayout, value.BuildLabel) is
            ("xbox_prx", "thug2_xbox_final_packed_prx") or ("xbox_pre", "thug2_xbox_final_extracted_pre")
            or ("windows_pre", "thug2_windows_final_extracted_pre") or ("windows_direct", "thug2_windows_final_direct")
            or ("xbox_disney", "disney_xbox_final") or ("gamecube_disney", "disney_gamecube_final");

}
