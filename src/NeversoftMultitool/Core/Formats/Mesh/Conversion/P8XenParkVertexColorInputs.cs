// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Numerics;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original inputs for the Project 8 Xbox 360 VertexColorOnly and Skate Park Decal default passes.</summary>
internal sealed record P8XenParkVertexColorInputs(uint MaterialChecksum, uint TextureChecksum, Vector4 Pass0Color,
    Ps2Texture Image, bool HasAuthoredUv0, ReadOnlyMemory<byte> TextureFetch)
{
    internal P8XenParkDecalState? Decal { get; init; }

    internal static bool TryRead(NextGenXenMaterialInfo? info, out uint texture, out Vector4 color)
    {
        texture = 0;
        color = default;
        if (info is not
            {
                ShaderChecksum: 0xA61354DB,
                RenderState: [1, ..],
                TextureChecksums: [var diffuse],
                PixelProperties: [var multiplier]
            } || diffuse == 0 || !IsFinite(multiplier))
        {
            return false;
        }
        texture = diffuse;
        color = multiplier;
        return true;
    }

    internal static P8XenParkDecalState? ReadDecal(NextGenXenMaterialInfo? info, out uint texture, out Vector4 color)
    {
        texture = 0;
        color = default;
        if (info is not
            {
                ShaderChecksum: 0x2BE4DCB2,
                RenderState: { Count: 12 } state,
                TextureChecksums: [var diffuse],
                PixelProperties: [var multiplier],
                VertexProperties: [var bias]
            } ||
            state[0] != 1 || diffuse == 0 || !IsFinite(multiplier) || !IsFinite(bias))
        {
            return null;
        }

        // Skate Park's _ENGINE_Default uses one diffuse image, a pixel color, and a vertex depth-bias property.
        // Keep the original property vector and render words for authoring without applying raster state.
        texture = diffuse;
        color = multiplier;
        return new(bias, state);
    }

    internal static void Attach(ModelDocument document, XbxScene.XbxScene scene, ArchiveAssetSource bank, CancellationToken token)
    {
        var skatePark = string.Equals(Path.GetFileName(bank.Backend.ArchivePath), P8XenParkSource.PackageName,
            StringComparison.OrdinalIgnoreCase);
        var draws = scene.Sectors.SelectMany(sector => sector.Meshes).ToLookup(mesh => mesh.MaterialChecksum);
        var vertexColors = new List<Binding>();
        var decals = new List<Binding>();
        for (var i = 0; i < scene.Materials.Length; i++)
        {
            var material = scene.Materials[i];
            if (!draws.Contains(material.Checksum))
            {
                continue;
            }
            // The Blender material is shared by every draw that uses it.
            var hasAuthoredUv0 = draws[material.Checksum].All(mesh => (mesh.P8XenUvDeclarations.GetValueOrDefault() & 2) != 0);
            if (TryRead(material.NextGenXen, out var texture, out var color))
            {
                vertexColors.Add(new(i, texture, color, hasAuthoredUv0, null));
            }
            else if (skatePark && hasAuthoredUv0 && ReadDecal(material.NextGenXen, out texture, out color) is { } decal)
            {
                decals.Add(new(i, texture, color, hasAuthoredUv0, decal));
            }
        }
        if (vertexColors.Count == 0 && decals.Count == 0)
        {
            return;
        }

        token.ThrowIfCancellationRequested();
        try
        {
            var bytes = bank.ReadBytes();
            // A failed optional Decal image cannot drop the already admitted VertexColorOnly frames.
            AttachImages(document, scene, bytes, vertexColors, token);
            AttachImages(document, scene, bytes, decals, token);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Optional authoring sources cannot remove the park's existing vertex-color geometry.
        }
    }

    private static void AttachImages(ModelDocument document, XbxScene.XbxScene scene, byte[] bank,
        List<Binding> bindings, CancellationToken token)
    {
        if (bindings.Count == 0)
        {
            return;
        }

        var requested = bindings.Select(binding => binding.Texture).ToHashSet();
        var textureFetches = new Dictionary<uint, ReadOnlyMemory<byte>>();
        var images = NextGenTexFile.ReadXenonSelection(bank, requested, token, textureFetches.Add)
            .ToDictionary(image => image.Checksum);
        foreach (var (index, texture, color, hasAuthoredUv0, decal) in bindings)
        {
            if (images.TryGetValue(texture, out var image))
            {
                document.Materials[index].P8XenVertexColor = new(scene.Materials[index].Checksum, texture, color,
                    image, hasAuthoredUv0, textureFetches.GetValueOrDefault(texture))
                {
                    Decal = decal
                };
            }
        }
    }

    private static bool IsFinite(Vector4 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && float.IsFinite(value.W);

    private readonly record struct Binding(int Index, uint Texture, Vector4 Color, bool HasAuthoredUv0,
        P8XenParkDecalState? Decal);
}

internal sealed record P8XenParkDecalState(Vector4 BiasProperty, IReadOnlyList<uint> RenderState);

internal sealed record BlendP8XenDecalState(float[] BiasProperty, uint[] RenderState, int[] SamplerOverrides);

internal sealed record BlendP8XenVertexColor(string MaterialChecksum, string TextureChecksum, float[] Pass0Color,
    string PngPath, bool HasAuthoredUv0, string TextureFetch)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BlendP8XenDecalState? Decal { get; init; }

    internal static BlendP8XenVertexColor Write(ZipArchive archive, P8XenParkVertexColorInputs source, HashSet<uint> written)
    {
        var path = $"native-p8-xen/{source.TextureChecksum:X8}.png";
        if (written.Add(source.TextureChecksum))
        {
            var image = source.Image;
            var rgba = image.Pixels ?? throw new InvalidDataException($"Missing source pixels for {source.TextureChecksum:X8}.");
            var png = ImageWriter.WritePngToMemory(image.Width, image.Height, rgba);
            using var entry = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
            entry.Write(png);
        }
        var color = source.Pass0Color;
        var decal = source.Decal;
        return new(source.MaterialChecksum.ToString("X8"), source.TextureChecksum.ToString("X8"),
            [color.X, color.Y, color.Z, color.W], path, source.HasAuthoredUv0, Convert.ToHexString(source.TextureFetch.Span))
        {
            Decal = decal is null ? null : new(
                [decal.BiasProperty.X, decal.BiasProperty.Y, decal.BiasProperty.Z, decal.BiasProperty.W],
                decal.RenderState.ToArray(),
                // Retail Decal P0 at 0x229B4 points to these sampler register, state key, value triples at 0x76460.
                [0, 0x10, 4, 0, 0x14, 4, 0, 0x18, 1])
        };
    }
}
