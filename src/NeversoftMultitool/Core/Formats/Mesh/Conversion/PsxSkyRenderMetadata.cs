namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Marks a primitive as belonging to a camera-locked sky/background layer.
///     PSX families derive this through <see cref="PsxSkyDomeClassifier" /> and
///     TRG <c>BackgroundCreate</c>; Spider-Man alternate-bank recovery admits
///     explicit registrations only. DDM, THPS3 PS2, THPS4 PS2/Windows,
///     THUG/THUG2 PS2, DS, and PSP use their proved authored joins. The
///     glTF exporter publishes it as mesh extras <c>neversoftSky</c> (+
///     <c>neversoftSkyColor</c>, the TRG SetSkyColor backdrop RGB); the in-app
///     viewer renders tagged meshes first without depth writes, camera-locks
///     them per frame (the engine zeroes the GTE translation for backgrounds),
///     draws them unlit, and excludes them from framing and the walk-mode
///     ground raycast; the Blender importer files tagged objects into a
///     hideable NeversoftSky collection.
///     <paramref name="LayerIndex" /> is the layer's paint rank within the sky
///     pass: 0 draws first (furthest back), higher ranks paint over it. For
///     TRG-authored PSX/DDM layers it comes from <c>BackgroundCreate</c>
///     registration order — see <see cref="PsxSkyDomeClassifier.Result" /> for
///     why that order is the engine's paint order. Manifest/set joins instead
///     preserve their proved scene order. Without an explicit rank a
///     multi-layer sky is ordered by three.js object id, which put l2a1's dome
///     over its skyline.
/// </summary>
public sealed record PsxSkyRenderMetadata(uint? SkyColor = null, int LayerIndex = 0)
    : NativeRenderMetadata("psx_sky")
{
    /// <summary>
    ///     A co-located distant backdrop that no <c>0xAB</c> registers (<see cref="PsxSkyDomeClassifier.Result" />): the
    ///     exports draw it with the sky, the native level leaves it out and names it, because no engine reading says the
    ///     game draws it as a background.
    /// </summary>
    internal bool Unregistered { get; init; }

    /// <summary>
    ///     The level's registering nodes disagree and its start node is not proven, so the layer set drawn is the first
    ///     registering node's; the native level draws it and names the doubt.
    /// </summary>
    internal bool StartNodeNotProven { get; init; }
}
