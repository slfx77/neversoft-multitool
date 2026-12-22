using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

public sealed class XbxMaterial
{
    public uint Checksum { get; init; }
    public uint NameChecksum { get; init; }
    public int NumPasses { get; init; }
    public int AlphaCutoff { get; init; }

    /// <summary>
    ///     Whether the file says that nothing is cut out: a stored cutoff of 0 turns the console's alpha test off.
    ///     Readers that do not know the cutoff leave this unset.
    /// </summary>
    internal bool HasNoAlphaTest { get; init; }

    public bool Sorted { get; init; }
    public float DrawOrder { get; init; }
    public bool SingleSided { get; init; }
    public bool NoBfc { get; init; }
    public int ZBias { get; init; }
    public bool Grassify { get; init; }
    public float GrassHeight { get; init; }
    public int GrassLayers { get; init; }
    public float SpecularPower { get; init; }
    public Vector3 SpecularColor { get; init; }
    public required XbxPass[] Passes { get; init; }

    /// <summary>
    ///     Raw, metadata-only THAW Xbox 360 v3 material state. Render-facing
    ///     <see cref="Passes" /> contains only the proven source-slot-zero base;
    ///     later role-zero passes, auxiliary GPU roles, and unproved packed
    ///     fields remain here.
    /// </summary>
    public ThawXenV3MaterialInfo? ThawXenV3 { get; init; }

    /// <summary>Original PS3 shader inputs behind the portable diffuse projection.</summary>
    public NextGenPs3MaterialInfo? NextGenPs3 { get; init; }

    /// <summary>Original m_sampPass0Cube binding of a supported PS3 water material.</summary>
    internal Ps3Bc1Cubemap? Ps3WaterReflection { get; set; }
    internal (SceneSampler Sampler, IReadOnlyList<SceneImageMipLevel>? LowerMips)? Ps3DiffuseSampling { get; set; }
    internal IReadOnlyList<SceneImageMipLevel>? XenDiffuseLowerMips { get; set; }
    internal IReadOnlyList<SceneImageMipLevel>? XenMaskLowerMips { get; set; }

    /// <summary>Original Xbox 360 shader inputs and state words for the source material version.</summary>
    public NextGenXenMaterialInfo? NextGenXen { get; init; }

    /// <summary>Original record, property bytes and technique sampler roles of a qualified Project 8 PS3 park.</summary>
    public P8Ps3ParkMaterialInfo? P8Ps3Park { get; init; }
    internal bool P8Ps3DiffuseIsUniformWhite { get; set; }
    public int? ProvingGroundDiffuseUv { get; init; }
    public float ProvingGroundDiffuseTiling { get; init; } = 1f;

    /// <summary>Native PSP GE registers; never interpret these as Xbox pass blend modes.</summary>
    public PspGeMaterialInfo? PspGe { get; init; }
}
