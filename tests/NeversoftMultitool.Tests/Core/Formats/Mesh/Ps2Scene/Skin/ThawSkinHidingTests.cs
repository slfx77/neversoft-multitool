// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Skin;

/// <summary>Hides the faces of a compiled skin that the rest of an outfit covers.</summary>
public sealed class ThawSkinHidingTests(TestPaths paths)
{
    private const string Wasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const int Table = 32;

    [Fact]
    public void OnlyTheCornersOfARemovedGroupStopDrawing()
    {
        var skin = Skin((0b001, 16), (0b110, 18), (0b010, 20));
        skin[21] = 0x80;

        Assert.Equal(0b1000u, ThawSkinHiding.RemovedBy(skin));
        Assert.Equal(1, ThawSkinHiding.Hide(skin, 0b010));

        Assert.Equal((0, 0x8000, 0x8000), (Corner(16), Corner(18), Corner(20)));

        int Corner(int place) => BitConverter.ToUInt16(skin, place);
    }

    [Fact]
    public void NothingChangesWithoutARemovedGroup()
    {
        var skin = Skin((0b001, 16));

        Assert.Equal(0, ThawSkinHiding.Hide(skin, 0));
        Assert.Equal(Skin((0b001, 16)), skin);
    }

    [Fact]
    public void ASkinThatEndsWithItsCommandsHidesNothing()
    {
        var skin = Skin()[..Table];

        Assert.Equal(0u, ThawSkinHiding.RemovedBy(skin));
        Assert.Equal(0, ThawSkinHiding.Hide(skin, uint.MaxValue));
    }

    [Theory]
    [InlineData(Table + 4, 2)] // more records than the file holds
    [InlineData(Table + 12, 31)] // a corner that is not in the commands
    public void ATableThatDoesNotFitIsRefused(int place, int value)
    {
        var skin = Skin((1, 16));
        BinaryPrimitives.WriteInt32LittleEndian(skin.AsSpan(place), value);

        Assert.Throws<InvalidDataException>(() => ThawSkinHiding.Hide(skin, 1));
    }

    /// <summary>Every record of the game names a corner that its part draws, so removing every group stops each of them once.</summary>
    [CorpusFact]
    public void EveryRecordNamesACornerThatIsDrawn()
    {
        var files = paths.FindSampleFiles(Wasteland, "*.skin.ps2").Select(File.ReadAllBytes).ToArray();
        Assert.SkipWhen(files.Length == 0, "The game's files are not there.");

        Assert.Equal((332, 120, 7755), (files.Length, files.Count(file => ThawSkinHiding.RemovedBy(file) != 0),
            files.Sum(file => ThawSkinHiding.Hide(file, uint.MaxValue))));
    }

    // Sixteen bytes of slots behind the header stand for the commands.
    private static byte[] Skin(params (int Groups, int Place)[] records)
    {
        var skin = new byte[Table + 8 + records.Length * 8];
        Write(12, Table);
        Write(Table, 0b1000);
        Write(Table + 4, records.Length);
        for (var i = 0; i < records.Length; i++)
        {
            Write(Table + 8 + i * 8, records[i].Groups);
            Write(Table + 12 + i * 8, records[i].Place);
        }

        return skin;

        void Write(int place, int value) => BinaryPrimitives.WriteInt32LittleEndian(skin.AsSpan(place), value);
    }
}
