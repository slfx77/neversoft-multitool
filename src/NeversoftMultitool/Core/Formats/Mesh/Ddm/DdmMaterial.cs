namespace NeversoftMultitool.Core.Formats.Mesh.Ddm;

/// <summary>
///     Material with texture reference and rendering properties.
/// </summary>
public sealed class DdmMaterial
{
    public required string Name { get; init; }
    public required string TextureName { get; init; }
    private uint _psxTextureIndex;
    private uint _flags;

    /// <summary>The companion PSX texture-name index at byte 128, not a draw priority.</summary>
    public uint PsxTextureIndex { get => _psxTextureIndex; init => _psxTextureIndex = value; }

    /// <summary>Legacy property name for the exact companion texture index; never use it for ordering.</summary>
    public uint DrawOrder { get => _psxTextureIndex; init => _psxTextureIndex = value; }
    public byte DiffuseR { get; init; }
    public byte DiffuseG { get; init; }
    public byte DiffuseB { get; init; }
    public byte DiffuseA { get; init; }
    public float Emissive { get; init; }
    public float SpecularLevel { get; init; }
    public float Glossiness { get; init; }
    /// <summary>Raw flags at byte 148: bit 0 requests additive blending; bit 1 disables culling.</summary>
    public uint Flags { get => _flags; init => _flags = value; }

    /// <summary>Legacy property name for the raw bit flags, not an exclusive blend-mode enum.</summary>
    public uint BlendMode { get => _flags; init => _flags = value; }
}
