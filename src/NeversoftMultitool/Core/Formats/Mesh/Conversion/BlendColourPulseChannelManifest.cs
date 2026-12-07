namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Portable, Blender-facing PS1 colour-pulse channel. Packet-domain keys
///     deliberately stay out of the direct Blend package: Blender materials
///     consume the same linear <c>Color</c> attribute as the portable glTF path.
/// </summary>
internal sealed class BlendColourPulseChannelManifest
{
    public required List<float[]> PortableKeys { get; init; }
    public required List<int> Intervals { get; init; }
    public byte InitialKeyIndex { get; init; }
    public byte InitialAccumulator { get; init; }

    /// <summary>
    ///     Whether the importer lerps <see cref="PortableKeys" /> in the display
    ///     domain and linearizes the result, as every consumer draws a v6
    ///     channel (<see cref="ModelColourPulseChannel.PortableDisplayInterpolation" />).
    /// </summary>
    public bool PortableDisplayInterpolation { get; init; }
}
