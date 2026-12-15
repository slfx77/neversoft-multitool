// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using QbKey = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Skin;

/// <summary>Reads the table that names the commands, the material and the layer of each section of a compiled skin.</summary>
public sealed class ThawSkinSectionTableTests(TestPaths paths)
{
    private const string Wasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const int TableStart = 32 + 8 + 2 * 64 + 8;

    [Fact]
    public void EachRecordNamesItsCommandsMaterialAndLayer()
    {
        var sections = ThawSkinSectionTable.Read(Skin([2, 1]));

        Assert.Equal(2, sections.Length);
        Assert.Equal((TableStart + 160, 0x11u, 0, 0x21u), (sections[0].Offset, sections[0].MaterialChecksum,
            sections[0].Pass, sections[0].MaterialName));
        Assert.Equal((TableStart + 208, 0x12u, 1, 0x22u), (sections[1].Offset, sections[1].MaterialChecksum,
            sections[1].Pass, sections[1].MaterialName));
        Assert.Equal(Ps2MeshFlags.ColorLocked, sections[1].Flags);
        Assert.Equal((new Vector3(4, 5, 6), new Vector3(1, 2, 3)), (sections[0].Center, sections[0].HalfExtent));
        Assert.Equal((sections[0].Offset + 8, sections[0].Offset + 12),
            (sections[0].CommandStart, sections[0].SetupStart));
    }

    [Theory]
    [InlineData(12, 1)] // the commands end elsewhere than the header says
    [InlineData(TableStart + 12, 16)] // the first section starts elsewhere
    [InlineData(TableStart + 163, 0x10)] // the section does not start with a tag
    [InlineData(4, 9)] // more sections than materials
    public void ATableThatDoesNotFillTheCommandsIsRefused(int offset, byte change)
    {
        var file = Skin([2, 1]);
        file[offset] += change;

        Assert.Empty(ThawSkinSectionTable.Read(file));
    }

    [Fact]
    public void AFileWithoutSectionsHasNone()
    {
        Assert.Empty(ThawSkinSectionTable.Read(new byte[16]));
        Assert.Empty(ThawSkinSectionTable.Read(new byte[64]));
    }

    /// <summary>A logo is the second or third layer of the shirt, and the player's colours do not reach it.</summary>
    [CorpusFact]
    public void AShirtNamesItsLogoLayers()
    {
        var path = paths.FindSampleFile(Wasteland, "shirt_m_tshirt01.skin.ps2");
        Assert.SkipWhen(path is null, "The game's files are not there.");

        var scene = ThawPs2SkinFile.Parse(path);

        uint shirt = QbKey.HashLower("tshirt_shirt"), sleeve = QbKey.HashLower("tshirt_sleeve");
        Assert.Equal([(shirt, 0, false), (shirt, 1, true), (shirt, 2, true), (sleeve, 0, false)],
            scene.MeshGroups.SelectMany(group => group.Meshes)
                .Select(mesh => (mesh.MaterialName, mesh.Pass, mesh.MeshFlags.HasFlag(Ps2MeshFlags.ColorLocked)))
                .Distinct().OrderBy(layer => layer.MaterialName == sleeve).ThenBy(layer => layer.Pass));

        // A logo is drawn once. The cloth repeats.
        var layers = scene.MeshGroups.SelectMany(group => group.Meshes).ToLookup(mesh => mesh.Pass > 0, mesh => mesh.MaterialChecksum);
        Assert.All(scene.Materials.Where(material => layers[true].Contains(material.Checksum)), logo => Assert.True(logo is { ClampU: true, ClampV: true }));
        Assert.All(scene.Materials.Where(material => layers[false].Contains(material.Checksum)), cloth => Assert.False(cloth.ClampU || cloth.ClampV));
    }

    [CorpusTheory]
    [InlineData(Wasteland, 332, 1132)]
    [InlineData("Tony Hawk's Project 8 (2006-9-22, PS2 - Final)", 547, 1614)]
    [InlineData("Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)", 547, 1625)]
    public void EverySkinStatesItsSections(string build, int skins, int sections)
    {
        var files = paths.FindSampleFiles(build, "*.skin.ps2").Select(File.ReadAllBytes)
            .Where(data => data.Length >= 32 && BitConverter.ToUInt32(data, 4) > 0)
            .ToArray();
        Assert.SkipWhen(files.Length == 0, "The game's files are not there.");

        var tables = files.Select(data => ThawSkinSectionTable.Read(data)).ToArray();

        Assert.DoesNotContain(tables, table => table.Length == 0);
        Assert.Equal((skins, sections), (files.Length, tables.Sum(table => table.Length)));
        Assert.All(files.Zip(tables), skin => AssertMaterialsMatchTheCommands(skin.First, skin.Second));
    }

    /// <summary>What a material states of the blending, the clamping and the alpha test is what its sections set.</summary>
    private static void AssertMaterialsMatchTheCommands(byte[] data, ThawSkinSection[] sections)
    {
        var materials = ThawPs2SkinFile.Parse(data).Materials.ToDictionary(material => material.Checksum);
        foreach (var section in sections)
        {
            var material = materials[section.MaterialChecksum];
            foreach (var write in ThawPs2SkinSetupMapping.ParseDirectBlockRegisters(data, section.SetupStart).SetupState!.Writes)
            {
                ulong? stated = (write.Register & 0xFF) switch
                {
                    0x08 => material.ClampUMode | ((ulong)material.ClampVMode << 2),
                    0x42 => material.RegAlpha,
                    0x47 => 0x5000B | ((ulong)material.AlphaRef << 4),
                    _ => null
                };
                Assert.Equal(stated ?? write.Value, write.Value);
            }
        }
    }

    /// <summary>One object, two materials and a section for each length, in 16-byte units.</summary>
    private static byte[] Skin(int[] lengths)
    {
        var file = new byte[TableStart + lengths.Length * 80 + lengths.Sum(length => 16 + length * 16)];
        Write(file, 0, 1, lengths.Length, 2, file.Length);
        var offset = TableStart + lengths.Length * 80;
        for (var i = 0; i < lengths.Length; i++)
        {
            var record = TableStart + i * 80;
            Write(file, record + 4, i == 0 ? 0 : (int)Ps2MeshFlags.ColorLocked, 0x11 + i, offset);
            float[] box = [1, 2, 3, 0, 4, 5, 6];
            Write(file, record + 32, [.. box.Select(BitConverter.SingleToInt32Bits)]);
            Write(file, record + 68, i, 0x21 + i);
            Write(file, offset, 0x60000000 | lengths[i], 0, 0x11000000, 0x50000000);
            offset += 16 + lengths[i] * 16;
        }

        return file;
    }

    private static void Write(byte[] file, int offset, params int[] words)
    {
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(offset + i * 4), words[i]);
        }
    }
}
