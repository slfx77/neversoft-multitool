namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;

/// <summary>A material of a compiled skin: what its sections set the graphics registers to, and the picture they draw.</summary>
/// <remarks>
///     The registers, the clamping and the alpha reference equal what the drawing commands set in each of the 4,371 sections
///     of American Wasteland, Project 8 and Proving Ground.
/// </remarks>
internal readonly record struct EntryRecord
{
    public required uint MaterialChecksum { get; init; }

    /// <summary>The flags of <see cref="Scene.Ps2MaterialFlags" />.</summary>
    public required uint Flags { get; init; }

    /// <summary>The blending, as the ALPHA register holds it.</summary>
    public required ulong Alpha { get; init; }

    /// <summary>How the picture goes on past its edges, as the CLAMP register holds it.</summary>
    public required ulong Clamp { get; init; }

    public required uint TextureChecksum { get; init; }

    /// <summary>The least alpha that is drawn.</summary>
    public required int AlphaRef { get; init; }

    public required uint OwnerObjectChecksum { get; init; }
    public required bool HasVertexColors { get; init; }
}
