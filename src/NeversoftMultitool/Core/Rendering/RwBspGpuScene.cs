using System.Numerics;
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Builds the ordered PS2 raster input for the admitted Foundry main WORLD.</summary>
internal sealed class RwBspGpuScene
{
    // Main WORLD target observed in the retail save. FRAME's VRAM address is not used by the tile rasterizer.
    private const ulong FoundryFrame = 0x0A0A0046;
    private const ulong FoundryTest = 0x5800D;
    private const ulong FoundryDither = 0x6071243571603524;
    private readonly RwBspNativeScene _source;
    private readonly RwBspGpuTextures _textures;
    private readonly StartupPacket[] _startupPackets;

    internal RwBspGpuScene(RwBspNativeScene source, CancellationToken token = default)
        : this(source, allowStartupProps: false, token)
    {
    }

    /// <summary>Prepares the composed scene for comparison against the original rigid and WORLD draws.</summary>
    internal static RwBspGpuScene PrepareComposedReference(RwBspNativeScene source, CancellationToken token) =>
        new(source, allowStartupProps: true, token);

    private RwBspGpuScene(RwBspNativeScene source, bool allowStartupProps, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (!allowStartupProps && source.StartupDraws.Count != 0)
        {
            throw new InvalidDataException("The WORLD raster route cannot yet preserve the composed startup objects.");
        }
        _source = source;
        Bounds = MeasureBounds(source, token);
        _startupPackets = PrepareStartupPackets(source.StartupDraws, token);
        _textures = new RwBspGpuTextures(source.Materials, source.StartupDraws, token);
        HasAnimatedUv = source.Materials.Any(static material => material.Uv?.Mode == RwBspUvMode.Clock);
    }

    internal ReadOnlyMemory<byte> TextureBytes => _textures.TextureBytes;
    internal bool HasAnimatedUv { get; }
    internal Bounds3 Bounds { get; }

    private static StartupPacket[] PrepareStartupPackets(IReadOnlyList<RwBspStartupDraw> draws, CancellationToken token)
    {
        if (draws.Count == 0)
        {
            return [];
        }
        var packets = new StartupPacket[draws.Count];
        for (var i = 0; i < packets.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var draw = draws[i];
            if (draw.Material.NeversoftMaterial?.PassHeader2 is not (0 or 0x08) ||
                (draw.Slot.GsAlpha & ~0xFF00000000UL) != 0 ||
                !RwBspMaterialProgram.TryGetSamplingRegisters(draw.Raster, new RwTextureSampler(draw.Raster.FilterAddressing),
                    out var sampling))
            {
                throw new InvalidDataException($"Unsupported rigid prop GS state for '{draw.Prop.Name}'.");
            }
            packets[i] = new StartupPacket(draw, sampling, RwBspStartupVertexLighting.Prepare(draw, token));
        }
        return packets;
    }

    private static Bounds3 MeasureBounds(RwBspNativeScene source, CancellationToken token)
    {
        var sectors = new HashSet<RwBspSection>(ReferenceEqualityComparer.Instance);
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var batch in source.Batches)
        {
            token.ThrowIfCancellationRequested();
            if (!sectors.Add(batch.Sector))
            {
                continue;
            }
            var vertices = batch.Sector.Vertices;
            for (var i = 0; i < vertices.Length; i++)
            {
                if ((i & 1023) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                var vertex = vertices[i];
                if (!float.IsFinite(vertex.X) || !float.IsFinite(vertex.Y) || !float.IsFinite(vertex.Z))
                {
                    throw new InvalidDataException("WORLD bounds contain a nonfinite vertex.");
                }
                minimum = Vector3.Min(minimum, vertex);
                maximum = Vector3.Max(maximum, vertex);
            }
        }
        if (!float.IsFinite(minimum.X))
        {
            throw new InvalidDataException("The WORLD has no geometry to frame.");
        }
        return new Bounds3(minimum, maximum);
    }

    /// <summary>Builds a frame. A software reference, when requested, consumes the same projected vertices.</summary>
    internal ThawWorldzoneGpuFrame BuildFrame(RwBspRasterCamera camera, int timeMilliseconds,
        ThawWorldzoneGpuFrameStorage? storage = null, CancellationToken token = default,
        ThawWorldzoneFrame? reference = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(camera.Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(camera.Width, 4096);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(camera.Height);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(camera.Height, 4096);
        if (reference is not null && (reference.Width != camera.Width || reference.Height != camera.Height))
            throw new ArgumentException("The reference buffer must have the camera dimensions.", nameof(reference));

        var triangles = storage?.Triangles ?? [];
        var drawStates = storage?.Draws ?? [];
        triangles.Clear();
        drawStates.Clear();
        var frame = new FrameTarget(camera, triangles, drawStates, reference);
        var submittedStartup = _startupPackets.Length == 0;
        foreach (var index in _source.VisiblePrimitiveIndices(camera.CullingMatrix(_source.Depth), token))
        {
            token.ThrowIfCancellationRequested();
            var batch = _source.Batches[index];
            var material = _source.Materials[batch.Source.MaterialIndex];
            if (!submittedStartup && material.Queue!.LatePhase)
            {
                SubmitStartup(frame, token);
                submittedStartup = true;
            }
            SubmitWorld(batch, material, frame, timeMilliseconds, token);
        }
        if (!submittedStartup)
        {
            SubmitStartup(frame, token);
        }

        var bins = ThawWorldzoneTileBins.Build(camera.Width, camera.Height, triangles, storage, token);
        return new ThawWorldzoneGpuFrame(camera.Width, camera.Height, 0, bins, triangles, drawStates);
    }

    private void SubmitWorld(RwBspDrawBatch batch, RwBspMaterialProgram material, in FrameTarget frame,
        int timeMilliseconds, CancellationToken token)
    {
        var framebuffer = MakeFramebuffer(material.Material.NeversoftMaterial!.Slot0.GsAlpha,
            material.Rgb != RwBspColorEquation.SourceColor, !material.Queue!.MasksDepthWrites);
        var draw = MakeDraw(frame, material.Raster, material.SamplingRegisters.GetValueOrDefault(), framebuffer);
        var uvOffset = material.Uv?.Evaluate(timeMilliseconds, frame.Camera.Forward) ?? Vector2.Zero;
        var first = frame.Triangles.Count;
        ProjectWorld(batch, draw, uvOffset, material.VertexColorScale, token);
        PublishDraw(draw, first);
    }

    private void SubmitStartup(in FrameTarget frame, CancellationToken token)
    {
        // The normal clump list is traversed between WORLD flushes. The saved single-player
        // load inserts the authored startup objects at its head, visiting reverse node order.
        for (var index = _startupPackets.Length - 1; index >= 0; index--)
        {
            token.ThrowIfCancellationRequested();
            var packet = _startupPackets[index];
            // Textured atomic PRIM enables ABE for these raster formats. The original ALPHA
            // selector yields Cs, and the crate's retained FIX is inactive with C=As.
            var framebuffer = MakeFramebuffer(packet.Source.Slot.GsAlpha, blend: true, depthWrite: true);
            var draw = MakeDraw(frame, packet.Source.Raster, packet.Sampling, framebuffer);
            var first = frame.Triangles.Count;
            ProjectStartup(packet, draw, token);
            PublishDraw(draw, first);
        }
    }

    private RasterDraw MakeDraw(in FrameTarget frame, RwPs2NativeTexture? raster, RwBspSamplingRegisters registers,
        ThawWorldzoneFramebufferState framebuffer)
    {
        var (texture, offset) = raster is null ? (null, 0u) : _textures.Get(raster);
        var (tex1, clamp) = registers;
        var tex0 = raster?.Tex0 ?? 0;
        var fragment = frame.Reference is null ? null : new ThawWorldzoneFragment(tex0, tex1, clamp, framebuffer, texture);
        var state = new ThawWorldzoneGpuDraw(framebuffer, (uint)(tex0 >> 32), unchecked((uint)tex1),
            (uint)(tex1 >> 32), unchecked((uint)clamp), (uint)(clamp >> 32), offset, 0, texture is null ? 0u : 1u);
        return new RasterDraw(frame, texture, fragment, state, frame.Draws.Count);
    }

    private static ThawWorldzoneFramebufferState MakeFramebuffer(ulong alpha, bool blend, bool depthWrite) =>
        ThawWorldzoneFramebufferState.FromRegisters(alpha, FoundryTest, FoundryFrame, blend, depthWrite,
            dthe: 1, dimx: FoundryDither);

    private static void PublishDraw(in RasterDraw draw, int firstTriangle)
    {
        if (draw.Frame.Triangles.Count != firstTriangle)
        {
            draw.Frame.Draws.Add(draw.State);
        }
    }

    private void ProjectWorld(RwBspDrawBatch batch, in RasterDraw draw, Vector2 uvOffset, Vector4 colorScale,
        CancellationToken token)
    {
        Span<ThawRasterVertex> polygon = stackalloc ThawRasterVertex[RwBspRasterCamera.MaximumPolygonVertices];
        var transform = draw.Frame.Camera.WorldToPerspective;
        for (var corner = 0; corner < batch.TriangleCorners.Length; corner += 3)
        {
            token.ThrowIfCancellationRequested();
            var a = ToWorldClip(batch, corner, transform, uvOffset, colorScale);
            var b = ToWorldClip(batch, corner + 1, transform, uvOffset, colorScale);
            var c = ToWorldClip(batch, corner + 2, transform, uvOffset, colorScale);
            var sourceTriangle = batch.TriangleCorners.Span[corner] / 3;
            ProjectTriangle(a, b, c, polygon, draw, sourceTriangle, token);
        }
    }

    private void ProjectStartup(in StartupPacket packet, in RasterDraw draw, CancellationToken token)
    {
        Span<ThawRasterVertex> polygon = stackalloc ThawRasterVertex[RwBspRasterCamera.MaximumPolygonVertices];
        var transform = packet.Source.LocalToWorld * draw.Frame.Camera.WorldToPerspective;
        var indices = packet.Source.TriangleIndices.Span;
        for (var corner = 0; corner < indices.Length; corner += 3)
        {
            token.ThrowIfCancellationRequested();
            var a = ToStartupClip(packet, indices[corner], transform);
            var b = ToStartupClip(packet, indices[corner + 1], transform);
            var c = ToStartupClip(packet, indices[corner + 2], transform);
            ProjectTriangle(a, b, c, polygon, draw, corner / 3, token);
        }
    }

    private void ProjectTriangle(RwBspClipVertex a, RwBspClipVertex b, RwBspClipVertex c,
        Span<ThawRasterVertex> polygon, in RasterDraw draw, int sourceTriangle, CancellationToken token)
    {
        var camera = draw.Frame.Camera;
        var triangles = draw.Frame.Triangles;
        var count = camera.ProjectTriangle(a, b, c, _source.Depth, polygon);
        for (var index = 2; index < count; index++)
        {
            if (!ThawWorldzoneGpuTriangle.TryCreate(polygon[0], polygon[index - 1], polygon[index], camera.Width,
                    camera.Height, true, draw.Texture, draw.Index, sourceTriangle, out var triangle))
                continue;

            if (triangles.Count >= Array.MaxLength / Unsafe.SizeOf<ThawWorldzoneGpuTriangle>())
                throw new InvalidDataException("Foundry triangles exceed the GPU upload capacity.");

            triangles.Add(triangle);
            draw.Frame.Reference?.DrawTriangle(polygon[0], polygon[index - 1], polygon[index], draw.Fragment!,
                draw.Texture, true, token, sourceTriangle);
        }
    }

    private static RwBspClipVertex ToWorldClip(RwBspDrawBatch batch, int corner, Matrix4x4 transform,
        Vector2 uvOffset, Vector4 colorScale)
    {
        var index = batch.GetVertexIndex(corner);
        var sector = batch.Sector;
        var color = sector.Colors![index];
        return new RwBspClipVertex(Vector3.Transform(sector.Vertices[index], transform),
            sector.UVs![index] + uvOffset, new Vector4(color.R, color.G, color.B, color.A) * colorScale);
    }

    private static RwBspClipVertex ToStartupClip(in StartupPacket packet, int index, Matrix4x4 transform) =>
        new(Vector3.Transform(packet.Source.Geometry.Vertices[index], transform),
            packet.Source.Geometry.UVs![index], packet.Colors[index]);

    private readonly record struct FrameTarget(RwBspRasterCamera Camera, List<ThawWorldzoneGpuTriangle> Triangles,
        List<ThawWorldzoneGpuDraw> Draws, ThawWorldzoneFrame? Reference);

    private readonly record struct RasterDraw(FrameTarget Frame, GsTexture? Texture, ThawWorldzoneFragment? Fragment,
        ThawWorldzoneGpuDraw State, int Index);

    private readonly record struct StartupPacket(RwBspStartupDraw Source, RwBspSamplingRegisters Sampling, Vector4[] Colors);
}
