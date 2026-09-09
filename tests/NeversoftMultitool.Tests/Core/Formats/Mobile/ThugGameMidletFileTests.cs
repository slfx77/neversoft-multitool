using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugGameMidletFileTests
{
    [Fact]
    public void Images_PreserveNamedDescriptorsOriginalPngAndOpaqueMetadata()
    {
        var fixture = GameMidletFixture.Create();
        var file = ThugGameMidletFile.Parse(fixture.Resource);
        Assert.Equal(3, file.Resources.Count);
        Assert.Null(file.Resources[0].Png);
        Assert.Null(file.Resources[0].PayloadOffset);
        Assert.Equal(new byte[] { 12, 34, 56 }, file.Metadata[file.DescriptorTableEnd..]);
        Assert.Equal("s1moto", file.Resources[1].Name);
        Assert.Equal(fixture.Png, file.Resources[1].Png);
        Assert.Equal(file.MetadataLength + 8, file.Resources[1].PayloadOffset);
        Assert.Equal(fixture.Pixels, file.Resources[1].Pixels);
        Assert.Equal(1, file.RequireImage("s1moto").Index);
        Assert.Throws<InvalidDataException>(() => file.RequireImage("unused"));
    }

    [Fact]
    public void Sprites_UseNamedBanksSignedGroupOriginsAndPreserveSkippedFields()
    {
        var fixture = GameMidletFixture.Create();
        fixture.Box[5] = 128;
        fixture.Box[6] = 128;
        var file = fixture.ParseSprites();
        Assert.Equal(32, file.Sprites.Count);
        Assert.Equal((1, "s1moto", (short)100, 0, -114, -107),
            (file.Sprites[0].ImageIndex, file.Sprites[0].ImageName, file.Sprites[0].RawSourceX,
                file.Sprites[0].SourceX, file.Sprites[0].OriginX, file.Sprites[0].OriginY));
        Assert.Equal((2, "s2moto", (short)242, 0),
            (file.Sprites[16].ImageIndex, file.Sprites[16].ImageName, file.Sprites[16].RawSourceX,
                file.Sprites[16].SourceX));
        Assert.Equal(-1, file.Sprites[0].UnusedA);
        Assert.Equal(-128, file.Sprites[0].UnusedB);
        Assert.Equal(fixture.Pixels[..8], file.Sprites[0].Pixels);
        Assert.Equal(fixture.Pixels[120..128], file.Sprites[31].Pixels);
    }

    [Fact]
    public void Sequences_RetainResetPoseDirectionalSelectorAndRelativeLoop()
    {
        var file = GameMidletFixture.Create().ParseSprites();
        var animation = file.TraceAnimation(29);
        Assert.Equal((29, 0, -1, 58, 0, 60, -2),
            (animation.Index, animation.AnimationIndex, animation.Facing, animation.StartWord,
                animation.CycleStartStep, animation.LoopWordOffset, animation.LoopDelta));
        Assert.Equal([0, 1], animation.Steps.Select(step => step.SpriteIndex));
        Assert.Equal([58, 59], animation.Steps.Select(step => step.WordOffset));
        var canvas = ThugGameMidletSpriteRenderer.GetCanvas(file, animation);
        Assert.Equal(new ThugAnimationCanvas(0, 0, 2, 1), canvas);
        Assert.Equal(file.Sprites[1].Pixels, ThugGameMidletSpriteRenderer.RenderStep(file, animation.Steps[1], canvas));
        Assert.Equal(61, file.Words.Count);
    }

    [Fact]
    public void Sequence_BackwardJumpIntoUnvisitedPrefixCanCloseByFallthrough()
    {
        var fixture = GameMidletFixture.Create();
        fixture.Seq = GameMidletFixture.Sequence(62, [0, 1, 2, 3, 4, -5]);
        var animation = fixture.ParseSprites().TraceAnimation(0);
        Assert.Equal([62, 58, 59, 60, 61], animation.Steps.Select(step => step.WordOffset));
        Assert.Equal([4, 0, 1, 2, 3], animation.Steps.Select(step => step.SpriteIndex));
        Assert.Equal(0, animation.CycleStartStep);
        Assert.Equal(63, animation.LoopWordOffset);
        Assert.Equal(-5, animation.LoopDelta);
    }

    [Theory]
    [InlineData("metadataLength")]
    [InlineData("descriptorCount")]
    [InlineData("payloadLength")]
    [InlineData("pngTruncated")]
    [InlineData("trailingData")]
    public void ResourceBounds_AreRejected(string kind)
    {
        var fixture = GameMidletFixture.Create();
        var data = fixture.Resource;
        var n = BinaryPrimitives.ReadInt32LittleEndian(data);
        switch (kind)
        {
            case "metadataLength": BinaryPrimitives.WriteInt32LittleEndian(data, int.MaxValue); break;
            case "descriptorCount":
                data[5] = 255;
                data[6] = 255;
                break;
            case "payloadLength": BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4 + n), -1); break;
            case "pngTruncated": data = data[..^1]; break;
            case "trailingData": data = [.. data, 0]; break;
        }

        Assert.Throws<InvalidDataException>(() => ThugGameMidletFile.Parse(data));
    }

    [Fact]
    public void UnsupportedImageKind_IsExplicitAndMissingSheetCannotBeGuessed()
    {
        var fixture = GameMidletFixture.Create();
        fixture.Resource[14] = 4; // kind of first descriptor "unused"
        Assert.Throws<NotSupportedException>(() => ThugGameMidletFile.Parse(fixture.Resource));
        var missing = ThugGameMidletFile.Parse(GameMidletFixture.ResourceFile(fixture.Png, "different"));
        Assert.Throws<InvalidDataException>(() => ThugGameMidletSpriteFile.Parse(fixture.Box, fixture.Seq, missing));
    }

    [Theory]
    [InlineData("boxCount")]
    [InlineData("dimensions")]
    [InlineData("sourceY")]
    [InlineData("sequenceCount")]
    [InlineData("pointer")]
    [InlineData("frame")]
    [InlineData("loopTable")]
    [InlineData("loopNegative")]
    [InlineData("noTerminator")]
    public void InvalidSpriteAndSequenceRelationships_AreRejected(string kind)
    {
        var fixture = GameMidletFixture.Create();
        switch (kind)
        {
            case "boxCount": fixture.Box[0] = 31; break;
            case "dimensions": fixture.Box[2] = 128; break;
            case "sourceY":
                fixture.Box[9] = 255;
                fixture.Box[10] = 255;
                break;
            case "sequenceCount": fixture.Seq[0]--; break;
            case "pointer": GameMidletFixture.Write16(fixture.Seq, 2, 0); break;
            case "frame": GameMidletFixture.Write16(fixture.Seq, 2 + 58 * 2, 32); break;
            case "loopTable": GameMidletFixture.Write16(fixture.Seq, 2 + 60 * 2, -4); break;
            case "loopNegative":
                GameMidletFixture.Write16(fixture.Seq, 2 + 59 * 2, -1);
                GameMidletFixture.Write16(fixture.Seq, 2 + 58 * 2, -1);
                break;
            case "noTerminator": GameMidletFixture.Write16(fixture.Seq, 2 + 60 * 2, 0); break;
        }

        Assert.Throws<InvalidDataException>(fixture.ParseSprites);
    }
}

internal sealed class GameMidletFixture(byte[] resource, byte[] box, byte[] seq, byte[] png, byte[] pixels)
{
    internal byte[] Resource { get; } = resource;
    internal byte[] Box { get; } = box;
    internal byte[] Seq { get; set; } = seq;
    internal byte[] Png { get; } = png;
    internal byte[] Pixels { get; } = pixels;

    internal ThugGameMidletSpriteFile ParseSprites()
    {
        return ThugGameMidletSpriteFile.Parse(Box, Seq, ThugGameMidletFile.Parse(Resource));
    }

    internal static GameMidletFixture Create()
    {
        var pixels = Enumerable.Range(0, 32)
            .SelectMany(index => new byte[] { (byte)index, (byte)(255 - index), 37, 255 }).ToArray();
        var png = ImageWriter.WritePngToMemory(32, 1, pixels);
        var box = new byte[321];
        box[0] = 32;
        for (var index = 0; index < 32; index++)
        {
            var offset = 1 + index * 10;
            new byte[] { 1, 2, 255, 128, 14, 21 }.CopyTo(box, offset);
            Write16(box, offset + 6, (index < 16 ? 100 : 242) + index % 16 * 2);
        }

        return new GameMidletFixture(ResourceFile(png), box, Sequence(58, [0, 1, -2]), png, pixels);
    }

    internal static byte[] Sequence(int start, short[] commands)
    {
        var seq = new byte[2 + (58 + commands.Length) * 2];
        Write16(seq, 0, 58 + commands.Length);
        for (var index = 0; index < 58; index++)
        {
            Write16(seq, 2 + index * 2, start);
        }

        for (var index = 0; index < commands.Length; index++)
        {
            Write16(seq, 2 + (58 + index) * 2, commands[index]);
        }

        return seq;
    }

    internal static byte[] ResourceFile(byte[] png, string firstSheet = "s1moto")
    {
        using var metadata = new MemoryStream();
        using (var writer = new BinaryWriter(metadata, Encoding.ASCII, true))
        {
            writer.Write((byte)3);
            writer.Write((short)3);
            foreach (var (name, kind, extra) in new[] { ("unused", 2, 0), (firstSheet, 1, 1), ("s2moto", 1, 2) })
            {
                writer.Write(Encoding.ASCII.GetBytes(name));
                writer.Write((byte)0);
                writer.Write((byte)kind);
                writer.Write((byte)extra);
            }

            writer.Write(new byte[] { 12, 34, 56 });
        }

        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.ASCII, true))
        {
            writer.Write((int)metadata.Length);
            writer.Write(metadata.ToArray());
            writer.Write(png.Length);
            writer.Write(png);
            writer.Write(png.Length);
            writer.Write(png);
        }

        return output.ToArray();
    }

    internal void WriteDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        for (var index = 0; index < 7; index++)
        {
            File.WriteAllBytes(Path.Combine(directory, $"l{index}.bin"), Resource);
        }

        File.WriteAllBytes(Path.Combine(directory, "s.box"), Box);
        File.WriteAllBytes(Path.Combine(directory, "s.seq"), Seq);
    }

    internal static void Write16(byte[] data, int offset, int value)
    {
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset, 2), checked((short)value));
    }
}