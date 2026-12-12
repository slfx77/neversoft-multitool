// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json.Nodes;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record P8Ps3TerrainDraw(int MeshIndex, int PrimitiveIndex,
    SceneTextureBinding Ambient, SceneTextureBinding Shadow, int AmbientAttribute, int ShadowAttribute);

/// <summary>Copies the two original baked-light samplers and their UV streams for a native inspection draw.</summary>
internal sealed class P8Ps3NativeTerrainLighting(ModelDocument document, XbxSceneNativeSource source,
    MeshChecksumTextureResolver textures, List<SceneImage> images, List<SceneSampler> samplers, List<P8Ps3TerrainDraw> draws)
{
    private readonly Dictionary<uint, byte[]?> _pixels = [];
    private readonly Dictionary<uint, SceneTextureBinding> _bindings = [];
    private int? _sampler;

    internal SceneAttributeStream[]? Copy(ModelPrimitive primitive, int meshIndex, int primitiveIndex, CancellationToken token)
    {
        if (primitive.P8Ps3TerrainLighting is not { } lighting || !MatchesMaterial(primitive.MaterialIndex, lighting) ||
            !CoversVertices(lighting.Uv5, primitive.Vertices.Length, token) ||
            !CoversVertices(lighting.Uv6, primitive.Vertices.Length, token) ||
            ReadPixels(lighting.Ambient, token) is not { Length: > 0 } ambientPng ||
            ReadPixels(lighting.Shadow, token) is not { Length: > 0 } shadowPng)
        {
            return null;
        }

        var attributes = new[]
        {
            CopyUv("UV5", "neversoft.p8.ps3.terrain.uv5", lighting.Uv5, token),
            CopyUv("UV6", "neversoft.p8.ps3.terrain.uv6", lighting.Uv6, token)
        };
        draws.Add(new P8Ps3TerrainDraw(meshIndex, primitiveIndex,
            Bind(lighting.Ambient, ambientPng, token), Bind(lighting.Shadow, shadowPng, token), 0, 1));
        return attributes;
    }

    private bool MatchesMaterial(int index, P8Ps3TerrainLighting lighting) =>
        (uint)index < (uint)document.Materials.Count && (uint)index < (uint)source.Scene.Materials.Length &&
        document.Materials[index] is { AlphaMode: ModelAlphaMode.Opaque } material &&
        source.Scene.Materials[index] is
        {
            P8Ps3Park:
            {
                IsShortRecord: false, DiffuseUvSet: 0, DiffuseUvScale: 1f,
                SamplerRoles: ["m_sampPass0Diffuse", "m_sampAmbientMap", "m_sampShadowMap"]
            },
            NextGenPs3:
            {
                ShaderChecksum: 0x961C0A84, DiffuseTextureIndex: 0,
                RenderState: [15, 0x44, 0, 0 or 0x437A0000, 0, 0, 0, 0, 0, 0, 0, 0],
                TextureChecksums: [_, var ambient, var shadow], PixelProperties: [var color]
            }
        } && color.W == 1f && color == material.BaseColor &&
        ambient != 0 && shadow != 0 && lighting.Ambient == ambient && lighting.Shadow == shadow;

    private byte[]? ReadPixels(uint checksum, CancellationToken token)
    {
        if (!_pixels.TryGetValue(checksum, out var png))
        {
            token.ThrowIfCancellationRequested();
            png = textures(checksum);
            _pixels.Add(checksum, png);
        }
        return png;
    }

    private SceneTextureBinding Bind(uint checksum, byte[] png, CancellationToken token)
    {
        if (_bindings.TryGetValue(checksum, out var existing))
        {
            return existing;
        }

        if (_sampler is null)
        {
            // The park provider supplies level zero. Repeating linear sampling is the inspection policy.
            _sampler = samplers.Count;
            samplers.Add(new SceneSampler(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat,
                SceneTextureFilter.Linear, SceneTextureFilter.Linear));
        }
        var binding = new SceneTextureBinding(images.Count, _sampler.Value);
        var extras = SceneJson.Serialize(new JsonObject { ["neversoftNativeChecksum"] = checksum });
        var lowerMips = source.P8Ps3ParkTextures?.MipChains.GetValueOrDefault(checksum)?.Decode(token);
        images.Add(new SceneImage($"ps3_tex_{checksum:X8}", png, extras, lowerMips));
        _bindings.Add(checksum, binding);
        return binding;
    }

    private static bool CoversVertices(Vector2[] coordinates, int count, CancellationToken token)
    {
        if (coordinates.Length != count)
        {
            return false;
        }
        for (var i = 0; i < count; i++)
        {
            if ((i & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            if (!float.IsFinite(coordinates[i].X) || !float.IsFinite(coordinates[i].Y))
            {
                return false;
            }
        }
        return true;
    }

    private static SceneAttributeStream CopyUv(string name, string semantic, Vector2[] coordinates, CancellationToken token)
    {
        var bytes = new byte[checked(coordinates.Length * 8)];
        for (var i = 0; i < coordinates.Length; i++)
        {
            if ((i & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8), coordinates[i].X);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8 + 4), coordinates[i].Y);
        }
        return new SceneAttributeStream(name, semantic, SceneAttributeDomain.Vertex, SceneAttributeComponentType.Float32,
            2, coordinates.Length, bytes);
    }
}
