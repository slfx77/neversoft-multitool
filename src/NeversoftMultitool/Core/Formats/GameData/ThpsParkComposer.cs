// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>A park built into one model file.</summary>
/// <param name="Model">The version-4 model file.</param>
/// <param name="Pieces">How many of the park's pieces were drawn.</param>
/// <param name="Hidden">How many pieces were left out because the game does not draw them (start points, gap pieces).</param>
/// <param name="Floor">How many floor pieces the builder generated.</param>
/// <param name="ShellObjects">How many objects the surrounding shell added.</param>
/// <param name="Unresolved">How many slots named no piece or a model the theme bank lacks.</param>
internal sealed record ThpsParkModel(byte[] Model, int Pieces, int Hidden, int Floor, int ShellObjects, int Unresolved);

/// <summary>The theme files a park is built from.</summary>
/// <param name="Bank">The theme's model bank, sked<i>T</i>.psx.</param>
/// <param name="Library">The theme's texture library, sked<i>T</i>_l.psx.</param>
/// <param name="Shell">The shell of the park's size, sked<i>T</i>_w<i>S</i>.psx.</param>
internal sealed record ThpsParkTheme(PsxV4RawModel Bank, PsxV4RawModel Library, PsxV4RawModel Shell);

/// <summary>Builds a park into one version-4 model, as the retail editor builds it to be played.</summary>
/// <remarks>
///     <para>
///         Each placed model is a copy of its theme-bank mesh turned by its rotation (vertices, normals and box), every
///         face made Gouraud (flag 0x800) and every corner given the editor's light colour byte for its world position
///         (THPS2 edmod.bin 0x10200 to 0x105DC). The generated level draws those bytes through a 256-entry grey ramp
///         (edmod.bin 0xBA3C), which the model carries as its RGBs chunk; the bank's own colour table and colour pulses
///         are not used. Pieces the game does not draw (flags 0x20: start points and gap pieces) are left out.
///     </para>
///     <para>
///         The shell's objects and meshes follow, unchanged except for their numbering, their texture indexes moved past
///         the bank's, and their Gouraud colour bytes moved to the ramp entry of the same grey, so the shell keeps the
///         colours its own table gives it. The texture section holds the bank's and the shell's texture hashes with the
///         textures from the theme's library.
///     </para>
///     <para>
///         Not reproduced: the editor's removal of faces hidden between neighbouring pieces, and its rewriting of each
///         face's terrain bits, which the renderer does not read.
///     </para>
/// </remarks>
internal static class ThpsParkComposer
{
    private const uint RgbsTag = 0x73424752;
    private const int RampEntries = 256;
    private const int MeshIndexOffset = 22;

    /// <summary>Builds a park.</summary>
    /// <param name="park">The park.</param>
    /// <param name="catalog">The editor's piece tables.</param>
    /// <param name="floor">The floor pieces, mapped to the park's theme.</param>
    /// <param name="lights">The light set of the park's theme and size.</param>
    /// <param name="theme">The theme files.</param>
    internal static ThpsParkModel Compose(ThpsPark park, ThpsParkCatalog catalog, ThpsParkFloorSet floor, ThpsParkLightSet lights,
        ThpsParkTheme theme)
    {
        var themeIndex = park.Theme ?? 0;
        var bank = theme.Bank;
        var sources = bank.Meshes.Select((mesh, model) =>
            ThpsParkLayout.Source(mesh, ThpsParkLayout.FlagsOf(catalog, themeIndex, model))).ToArray();
        var grid = ThpsParkGrid.FromPark(park, catalog, themeIndex, bank.Meshes.Count, out var unresolved);
        var placements = ThpsParkLayout.Place(grid, sources, floor);
        var field = ThpsParkLighting.Build(lights, park.Width, park.Height);

        var objects = new List<byte[]>();
        var meshes = new List<PsxV4MeshBlock>();
        var names = new List<uint>();
        var hidden = 0;
        var floorCount = 0;
        foreach (var placement in placements)
        {
            if (placement.Model >= sources.Length)
            {
                unresolved++;
                continue;
            }

            if ((sources[placement.Model].Flags & ThpsParkLayout.HiddenFlag) != 0)
            {
                hidden++;
                continue;
            }

            floorCount += placement.Floor ? 1 : 0;
            objects.Add(ObjectRecord(placement.X, placement.Y, placement.Z, meshes.Count));
            meshes.Add(Lit(bank.Meshes[placement.Model], placement, field));
            names.Add(bank.MeshNameHashes[placement.Model]);
        }

        var drawn = meshes.Count;
        var shell = theme.Shell;
        var ramp = Ramp();
        var shellColours = Greys(shell.Chunk(RgbsTag));
        foreach (var record in shell.Objects)
        {
            var copy = (byte[])record.Clone();
            var mesh = BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(MeshIndexOffset));
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(MeshIndexOffset), (ushort)(mesh + drawn));
            objects.Add(copy);
        }

        foreach (var source in shell.Meshes)
        {
            meshes.Add(Moved(source, drawn, bank.Textures.Hashes.Count, shellColours));
        }

        names.AddRange(shell.MeshNameHashes);
        var textures = PsxV4TextureSection.Compose([.. bank.Textures.Hashes, .. shell.Textures.Hashes], [theme.Library.Textures]);
        var model = PsxV4ModelWriter.Write(objects, meshes, [new PsxV4Chunk(RgbsTag, ramp)], names, textures);
        return new ThpsParkModel(model, drawn - floorCount, hidden, floorCount, shell.Objects.Count, unresolved);
    }

    private static PsxV4MeshBlock Lit(PsxV4MeshBlock source, ThpsParkPlacement placement, ThpsParkLightField field)
    {
        var mesh = source.Clone();
        mesh.NextLod = PsxV4MeshBlock.NoLod;
        mesh.Bounds = ThpsParkLayout.Rotate(source.Bounds, placement.Rotation);
        for (var i = 0; i < mesh.VertexCount; i++)
        {
            mesh.SetVertex(i, Turned(mesh.Vertex(i), placement.Rotation));
        }

        for (var i = 0; i < mesh.NormalCount; i++)
        {
            mesh.SetNormal(i, Turned(mesh.Normal(i), placement.Rotation));
        }

        for (var face = 0; face < mesh.FaceCount; face++)
        {
            var flags = mesh.FaceFlags(face);
            mesh.SetFaceFlags(face, (ushort)(flags | PsxV4MeshBlock.GouraudFace));
            var corners = (flags & PsxV4MeshBlock.TriangleFace) != 0 ? 3 : 4;
            for (var corner = 0; corner < corners; corner++)
            {
                var vertex = mesh.Vertex(mesh.FaceCorner(face, corner));
                mesh.SetFaceColour(face, corner, field.At(placement.X + vertex.X, placement.Z + vertex.Z));
            }
        }

        return mesh;
    }

    private static PsxV4MeshBlock Moved(PsxV4MeshBlock source, int meshOffset, int textureOffset, byte[] greys)
    {
        var mesh = source.Clone();
        if (mesh.NextLod != PsxV4MeshBlock.NoLod)
        {
            mesh.NextLod = (ushort)(mesh.NextLod + meshOffset);
        }

        for (var face = 0; face < mesh.FaceCount; face++)
        {
            if (mesh.FaceTextureIndex(face) is { } index)
            {
                mesh.SetFaceTextureIndex(face, index + textureOffset);
            }

            if ((mesh.FaceFlags(face) & PsxV4MeshBlock.GouraudFace) == 0)
            {
                continue;
            }

            for (var corner = 0; corner < 4; corner++)
            {
                var entry = mesh.FaceColour(face, corner);
                if (entry < greys.Length)
                {
                    mesh.SetFaceColour(face, corner, greys[entry]);
                }
            }
        }

        return mesh;
    }

    private static PsxV4Vertex Turned(PsxV4Vertex vertex, int rotation)
    {
        var (x, z) = ThpsParkLayout.Rotate(vertex.X, vertex.Z, rotation);
        return vertex with { X = unchecked((short)x), Z = unchecked((short)z) };
    }

    private static byte[] ObjectRecord(int x, int y, int z, int mesh)
    {
        var record = new byte[PsxV4RawModel.ObjectSize];
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), x << 12);
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(8), y << 12);
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(12), z << 12);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(MeshIndexOffset), (ushort)mesh);
        return record;
    }

    // The generated level's colour table: entry i is the grey (i, i, i).
    private static byte[] Ramp()
    {
        var ramp = new byte[RampEntries * 4];
        for (var i = 0; i < RampEntries; i++)
        {
            ramp[i * 4] = ramp[(i * 4) + 1] = ramp[(i * 4) + 2] = (byte)i;
        }

        return ramp;
    }

    // For each entry of a colour table, the ramp entry of its grey: the rounded mean of its three channels.
    private static byte[] Greys(byte[]? table)
    {
        if (table is null)
        {
            return [];
        }

        var greys = new byte[table.Length / 4];
        for (var i = 0; i < greys.Length; i++)
        {
            greys[i] = (byte)((table[i * 4] + table[(i * 4) + 1] + table[(i * 4) + 2] + 1) / 3);
        }

        return greys;
    }
}
