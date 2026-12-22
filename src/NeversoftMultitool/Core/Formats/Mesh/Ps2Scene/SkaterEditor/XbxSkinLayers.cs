// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>
///     Takes a skin of an Xbox or Windows game apart into the layers that the PS2 games store one by one. There a layer is a mesh,
///     here it is a pass of the material, with texture coordinates of its own for the same triangles.
/// </summary>
internal static class XbxSkinLayers
{
    private const byte Solid = 128;

    /// <summary>Takes a skin apart.</summary>
    /// <param name="skin">The skin.</param>
    /// <param name="hidden">The faces that the other parts hide.</param>
    /// <returns>The layers, and how many of the faces the skin has.</returns>
    internal static (ParsedPs2Scene Layers, int Hidden) Of(XbxScene.XbxScene skin, IReadOnlyCollection<CasXboxPolyRemovalEntry> hidden)
    {
        var materials = skin.Materials.DistinctBy(static material => material.Checksum).ToDictionary(static material => material.Checksum);
        var names = new HashSet<uint>(materials.Keys);
        var layers = new Dictionary<(uint Material, int Pass), Ps2Material>();
        var groups = new List<Ps2MeshGroup>(skin.Sectors.Length);
        var count = 0;
        foreach (var sector in skin.Sectors)
        {
            var meshes = new List<Ps2Mesh>();
            for (var order = 0; order < sector.Meshes.Length; order++)
            {
                var mesh = sector.Meshes[order];
                if (!materials.TryGetValue(mesh.MaterialChecksum, out var material))
                {
                    throw new InvalidDataException($"The skin draws with a material 0x{mesh.MaterialChecksum:X8} that it does not have.");
                }

                var faces = hidden.Where(face => face.MeshLoadOrder == order);
                var strip = mesh.IsPreTriangulated ? Join(mesh.FaceIndices) : mesh.FaceIndices;
                var corners = mesh.IsPreTriangulated ? FindTriangles(strip, faces) : FindCorners(strip, faces);
                count += corners.Count;
                for (var number = 0; number < material.Passes.Length; number++)
                {
                    if (number > 0 && !IsDrawn(material.Passes[number]))
                    {
                        continue;
                    }

                    if (!layers.TryGetValue((material.Checksum, number), out var layer))
                    {
                        layers[(material.Checksum, number)] = layer = ReadLayer(material, number, names);
                    }

                    meshes.Add(new Ps2Mesh
                    {
                        Checksum = sector.Checksum,
                        MaterialChecksum = layer.Checksum,
                        MaterialName = material.NameChecksum,
                        MeshFlags = (material.Passes[number].Flags & XbxMaterialFlags.PassColorLocked) != 0 ? Ps2MeshFlags.ColorLocked : 0,
                        Pass = number,
                        Vertices = ReadStrip(mesh, strip, number, material.Passes[number], corners)
                    });
                }
            }

            groups.Add(new Ps2MeshGroup { Checksum = sector.Checksum, Meshes = meshes });
        }

        return (new ParsedPs2Scene
        {
            MaterialVersion = 0,
            MeshVersion = 0,
            VertexVersion = 0,
            Materials = [.. layers.Values],
            MeshGroups = groups
        }, count);
    }

    // A pass that mirrors its surroundings has no coordinates of its own.
    private static bool IsDrawn(XbxPass pass) =>
        pass.TextureChecksum != 0 && pass.BlendMode is >= 1 and <= 6 && (pass.Flags & XbxMaterialFlags.Environment) == 0;

    private static Ps2Material ReadLayer(XbxMaterial material, int number, HashSet<uint> names)
    {
        var pass = material.Passes[number];
        var name = material.Checksum;
        while (number > 0 && !names.Add(name))
        {
            name = unchecked(name + 1);
        }

        return new Ps2Material
        {
            Checksum = name,
            Flags = pass.Flags,
            TextureChecksum = pass.TextureChecksum,
            // An alpha of 255 is 128 on the PS2.
            AlphaRef = (material.AlphaCutoff + 1) / 2,
            ClampUMode = pass.UAddressing == XbxPass.Clamp ? 1u : 0,
            ClampVMode = pass.VAddressing == XbxPass.Clamp ? 1u : 0,
            RegAlpha = BlendRegister(pass)
        };
    }

    // The equation is (A - B) * C + D, with two bits for each. The fixed modes have C in the upper half.
    private static ulong BlendRegister(XbxPass pass) => pass.BlendMode switch
    {
        1 => 0x48,
        2 => 0x68 | ((ulong)pass.FixedAlpha << 32),
        3 => 0x42,
        4 => 0x62 | ((ulong)pass.FixedAlpha << 32),
        5 => 0x44,
        6 => 0x64 | ((ulong)pass.FixedAlpha << 32),
        _ => 0
    };

    // THUG source, sScene::HidePolys: the first place in the strip with these three corners in this order.
    private static HashSet<int> FindCorners(ushort[] strip, IEnumerable<CasXboxPolyRemovalEntry> hidden)
    {
        var corners = new HashSet<int>();
        foreach (var face in hidden)
        {
            var corner = strip.AsSpan().IndexOf(face.VertexIndices) + 2;
            if (corner >= 2)
            {
                corners.Add(corner);
            }
        }

        return corners;
    }

    // American Wasteland's reader gives single triangles. Behind each other they are a strip in which only every third corner
    // ends one, and in which every second triangle has its first two corners the other way round.
    private static ushort[] Join(ushort[] triangles)
    {
        var strip = (ushort[])triangles.Clone();
        for (var i = 3; i + 2 < strip.Length; i += 6)
        {
            (strip[i], strip[i + 1]) = (strip[i + 1], strip[i]);
        }

        return strip;
    }

    private static HashSet<int> FindTriangles(ushort[] strip, IEnumerable<CasXboxPolyRemovalEntry> hidden)
    {
        var faces = hidden.Select(static face => Sorted(face.VertexIndices)).ToHashSet();
        return faces.Count == 0
            ? []
            : [.. Enumerable.Range(0, strip.Length / 3).Where(i => faces.Contains(Sorted(strip[(i * 3)..((i * 3) + 3)])))
                .Select(static i => (i * 3) + 2)];
    }

    private static (ushort, ushort, ushort) Sorted(ushort[] corners)
    {
        Array.Sort(corners);
        return (corners[0], corners[1], corners[2]);
    }

    private static Ps2Vertex[] ReadStrip(XbxMesh mesh, ushort[] corners, int number, XbxPass pass, HashSet<int> hidden)
    {
        var further = number > 0 && number <= mesh.ExtraTexCoords.Length ? mesh.ExtraTexCoords[number - 1] : null;
        var strip = new Ps2Vertex[corners.Length];
        var tint = pass.Tint;
        for (var i = 0; i < strip.Length; i++)
        {
            var index = corners[i];
            var vertex = mesh.Vertices[index];
            var colour = vertex.HasColor ? vertex.Color : Vector4.One;
            var place = further?[index] ?? vertex.TexCoord;
            // On the PS2 the first row of a picture is the lowest one.
            strip[i] = new Ps2Vertex(vertex.Position, vertex.Normal, Byte(colour.X * tint.X), Byte(colour.Y * tint.Y), Byte(colour.Z * tint.Z),
                (pass.Flags & XbxMaterialFlags.PassIgnoreVertexAlpha) != 0 ? Solid : Byte(colour.W), place.X, 1 - place.Y, vertex.HasNormal, vertex.HasColor,
                hasUV: true, isStripRestart: hidden.Contains(i) || (mesh.IsPreTriangulated && i % 3 != 2), vertex.BoneIndex0, vertex.BoneIndex1, vertex.BoneIndex2,
                vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2, vertex.HasSkinData);
        }

        return strip;
    }

    private static byte Byte(float channel) => (byte)Math.Clamp((channel * Solid) + 0.5f, 0, byte.MaxValue);
}
