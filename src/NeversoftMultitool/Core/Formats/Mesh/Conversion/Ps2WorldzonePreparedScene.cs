using System.Numerics;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Detached admitted WorldZone draws, before portable material and geometry projection.</summary>
/// <remarks>Consumers own their rendering policy; missing registers and textures are not inferred.</remarks>
internal sealed record Ps2WorldzonePreparedScene(
    string SourceName, WorldzoneTimeOfDay TimeOfDay, float CoordinateScale,
    IReadOnlyList<Ps2WorldzonePreparedDraw> Draws)
{
    internal Ps2WorldzoneFog? Fog { get; init; }
    /// <summary>Story visibility choices and the states applied to this draw snapshot.</summary>
    internal IReadOnlyList<ModelVisibilityGroup> VisibilityGroups { get; init; } = [];

    /// <summary>The separately owned authored sky geometry, outside course bounds and world submission.</summary>
    internal Ps2WorldzonePreparedSky? Sky { get; init; }
}

internal sealed record Ps2WorldzonePreparedSky(string SourceName, uint Colour, IReadOnlyList<Ps2WorldzonePreparedDraw> Draws);

/// <summary>Identifies a decoded leaf occurrence independently of visibility and material sorting.</summary>
internal readonly record struct Ps2WorldzoneDrawId(string MdlName, int LeafIndex, string Space, int PlacementIndex);

/// <summary>One retained original strip and its placement, with no normalized or synthetic material.</summary>
/// <param name="Id">Original PAK offset name, leaf and placement ordinals.</param>
/// <param name="DrawOrdinal">Original contiguous emission ordinal, retained after qualified group scheduling.</param>
/// <param name="RenderOrder">Existing compatibility ordering hint, not proof of runtime submission order.</param>
/// <param name="Vertices">Decoded source positions, byte RGBA, normals and UVs. The existing decoder
/// marks an independent batch's first vertex as ADC; SourcePositionW retains the unmodified W lane.
/// Vertex order remains the original strip upload order, before triangle parity adjustment.</param>
/// <param name="Indices">Triangle indices into Vertices; the last index is the original provoking vertex.
/// ADC suppresses a kick without resetting parity. For a kick at k, the source-order triangle is
/// (k-2,k-1,k), within SourceBatchStarts, independently of the first two parity-adjusted indices.</param>
/// <param name="Transform">Row-vector source-to-world transform, including the requested coordinate scale.</param>
/// <param name="State">Known source GS state; null fields remain unresolved.</param>
/// <param name="TextureResolution">Original catalog occurrence, without synthetic checksum substitution.</param>
/// <param name="Texture">Original decoded GS-domain pixels, or null when exact recovery is unavailable.</param>
/// <param name="NodeColour">Original packed node color, not multiplied into the vertex snapshot.</param>
/// <param name="NodeFlags">Original node flags.</param>
/// <param name="BoundingSphere">Original source-space bounding sphere.</param>
/// <param name="Billboard">Original source-space camera-facing descriptor, without a baked orientation.</param>
internal sealed record Ps2WorldzonePreparedDraw(
    Ps2WorldzoneDrawId Id, int DrawOrdinal, uint RenderOrder,
    ReadOnlyMemory<Ps2Vertex> Vertices, ReadOnlyMemory<int> Indices, Matrix4x4 Transform,
    Ps2GsRenderMetadata State, Ps2GeomTextureResolution TextureResolution, GsTexture? Texture,
    uint NodeColour, uint NodeFlags, Vector4 BoundingSphere, Ps2BillboardDescriptor? Billboard)
{
    /// <summary>
    /// Detached independent strip starts in Vertices. Zero is implicit if absent. Each batch
    /// primes two source vertices; no kick reads across a boundary. ADC does not start a batch.
    /// </summary>
    internal ReadOnlyMemory<int> SourceBatchStarts { get; init; }

    /// <summary>Validated source VU dispatch, null when any contributing dispatch is unresolved.</summary>
    internal int? DrawDispatch { get; init; }

    /// <summary>Raw VU clip-depth input from one validated static level draw template.</summary>
    internal float? DepthTag { get; init; }

    /// <summary>Original bone-free level tree in world space, excluding placed object and sky resources.</summary>
    internal bool IsStaticLevel { get; init; }
    internal Ps2WorldzoneLeafBounds? Bounds { get; init; }
    internal Ps2WorldzoneReflectionInput? Reflection { get; init; }
    internal Ps2WorldzoneUvMotion? UvMotion { get; init; }

    /// <summary>Proven passed owner and primary slot; null keeps this draw as a source-order barrier.</summary>
    internal ZoneTextureGroup? SubmissionGroup { get; init; }

    /// <summary>RGB selected by the level script and the geometry hierarchy for a supported VU draw.</summary>
    internal uint? SectorColour { get; init; }
}
