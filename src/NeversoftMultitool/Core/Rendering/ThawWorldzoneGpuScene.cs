// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Retains original texture data once while building ordered geometry for each camera frame.</summary>
internal sealed class ThawWorldzoneGpuScene
{
    private readonly Ps2WorldzonePreparedScene _scene;
    private readonly Ps2WorldzonePreparedSky? _sky;
    private readonly Dictionary<GsTexture, uint> _textureOffsets = new(ReferenceEqualityComparer.Instance);

    internal ThawWorldzoneGpuScene(Ps2WorldzonePreparedScene scene, bool skyBackground, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        token.ThrowIfCancellationRequested();
        _scene = scene;
        _sky = skyBackground ? scene.Sky ?? throw new InvalidDataException("The original level sky is unavailable.") : null;
        using var textures = new MemoryStream();
        if (_sky is { } sky)
        {
            PackTextures(sky.Draws, textures, token);
        }
        PackTextures(scene.Draws, textures, token);
        TextureBytes = textures.Length == 0
            ? new byte[sizeof(uint)] : textures.GetBuffer().AsMemory(0, checked((int)textures.Length));
        HasAnimatedUv = scene.Draws.Any(static draw => draw.UvMotion is not null);
    }

    internal ReadOnlyMemory<byte> TextureBytes { get; }
    internal bool HasAnimatedUv { get; }

    private void PackTextures(IReadOnlyList<Ps2WorldzonePreparedDraw> draws, MemoryStream buffer, CancellationToken token)
    {
        foreach (var draw in draws)
        {
            token.ThrowIfCancellationRequested();
            if (draw.Texture is not { } texture || !ThawWorldzoneDrawState.FromDraw(draw).Textured ||
                _textureOffsets.ContainsKey(texture))
            {
                continue;
            }

            var record = ThawWorldzoneTextureUpload.Pack(texture, token);
            if (buffer.Length + record.Length > Array.MaxLength)
            {
                throw new InvalidDataException("WorldZone textures exceed the GPU upload capacity.");
            }

            _textureOffsets.Add(texture, (uint)buffer.Length);
            buffer.Write(record);
        }
    }

    /// <summary>Builds one frame. If storage is supplied, the result borrows it until the next build into that storage.</summary>
    internal ThawWorldzoneGpuFrame BuildFrame(ThawWorldzonePerspective camera, uint gameTimeMilliseconds,
        ThawWorldzoneGpuFrameStorage? storage = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var triangles = storage?.Triangles ?? [];
        var drawStates = storage?.Draws ?? [];
        triangles.Clear();
        drawStates.Clear();
        if (_sky is { } sky)
        {
            ProjectDraws(sky.Draws, camera.ForSky(), sky.Colour, null, 0, triangles, drawStates, token);
        }
        var skyTriangles = triangles.Count;
        ProjectDraws(_scene.Draws, camera, null, _scene.Fog, gameTimeMilliseconds, triangles, drawStates, token);
        var bins = ThawWorldzoneTileBins.Build(camera.Width, camera.Height, triangles, storage, token);
        token.ThrowIfCancellationRequested();
        return new ThawWorldzoneGpuFrame(camera.Width, camera.Height, skyTriangles, bins, triangles, drawStates);
    }

    private void ProjectDraws(IReadOnlyList<Ps2WorldzonePreparedDraw> draws, ThawWorldzonePerspective camera,
        uint? skyColour, Ps2WorldzoneFog? sceneFog, uint gameTimeMilliseconds,
        List<ThawWorldzoneGpuTriangle> triangles, List<ThawWorldzoneGpuDraw> drawStates, CancellationToken token)
    {
        var view = camera.CreateView(_scene.CoordinateScale);
        foreach (var draw in draws)
        {
            token.ThrowIfCancellationRequested();
            var state = ThawWorldzoneDrawState.FromDraw(draw);
            var texture = state.Textured ? draw.Texture : null;
            if (state.Textured && texture is null)
            {
                continue;
            }

            var fog = camera.ResolveFog(draw, sceneFog);
            var drawIndex = drawStates.Count;
            if (drawIndex >= Array.MaxLength / Unsafe.SizeOf<ThawWorldzoneGpuDraw>())
            {
                throw new InvalidDataException("WorldZone draws exceed the GPU upload capacity.");
            }

            var firstTriangle = triangles.Count;
            var target = new GpuTriangleTarget(triangles, camera.Width, camera.Height, drawIndex, state.Gouraud, texture);
            camera.EmitTriangles(draw, view.GetPlacement(draw), ThawWorldzoneDrawState.ResolveTint(draw, skyColour),
                view.CoordinateScale, state.Gouraud, target, token, fog,
                draw.UvMotion?.Sample(gameTimeMilliseconds) ?? Vector2.Zero);
            if (triangles.Count != firstTriangle)
            {
                drawStates.Add(ThawWorldzoneGpuDraw.Create(state, texture is null ? 0u : _textureOffsets[texture], fog?.Fog.Rgb));
            }
        }
    }

    private readonly struct GpuTriangleTarget(List<ThawWorldzoneGpuTriangle> triangles,
        int width, int height, int drawIndex, bool gouraud, GsTexture? texture) : IThawWorldzoneTriangleTarget
    {
        public void Emit(int sourceTriangleIndex, ThawRasterVertex a, ThawRasterVertex b, ThawRasterVertex c,
            CancellationToken token)
        {
            if (ThawWorldzoneGpuTriangle.TryCreate(a, b, c, width, height, gouraud, texture,
                    drawIndex, sourceTriangleIndex, out var triangle))
            {
                if (triangles.Count >= Array.MaxLength / Unsafe.SizeOf<ThawWorldzoneGpuTriangle>())
                {
                    throw new InvalidDataException("WorldZone triangles exceed the GPU upload capacity.");
                }

                triangles.Add(triangle);
            }
        }
    }
}

internal sealed class ThawWorldzoneGpuFrame(int width, int height, int skyTriangles, ThawWorldzoneTileBins bins,
    List<ThawWorldzoneGpuTriangle> triangles, List<ThawWorldzoneGpuDraw> draws)
{
    internal int Width { get; } = width;
    internal int Height { get; } = height;
    internal int SkyTriangles { get; } = skyTriangles;
    internal ThawWorldzoneTileBins Bins { get; } = bins;
    internal ReadOnlySpan<ThawWorldzoneGpuTriangle> Triangles => CollectionsMarshal.AsSpan(triangles);
    internal ReadOnlySpan<ThawWorldzoneGpuDraw> Draws => CollectionsMarshal.AsSpan(draws);
}
