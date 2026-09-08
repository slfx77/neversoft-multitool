namespace NeversoftMultitool.Core.Formats.Mesh.N64;

/// <summary>What a carved N64 model bundle holds.</summary>
public enum N64BundleClass
{
    /// <summary>An authored-empty slot — the PS1 <c>_l</c> texture library, reduced to a 24-byte header.</summary>
    Empty,

    /// <summary>A character, vehicle or prop. Model-space geometry, viewed in isolation.</summary>
    CharacterProp,

    /// <summary>The PS1 <c>_o</c> object bank: world-placed props for one level.</summary>
    ObjectBank,

    /// <summary>Level geometry — the PS1 <c>_g</c> file, or a THPS bare-stem level.</summary>
    Level
}
