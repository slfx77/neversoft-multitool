using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

/// <summary>Checks complete source-channel retention and the fresh inactive binding required for native preparation.</summary>
public sealed class RwFrameAnimationTests(TestPaths paths)
{
    private const string PluginReason = "DFF plugin 0x00000108 in chunk 0x000E requires the compatibility viewer.";
    private const string BuildName = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
    private static readonly byte[] _firstName = [0x61, 0, 0xFE, 0x7F];
    private static readonly byte[] _secondName = [0x62, 0];
    private static readonly float[] _triples = [1, -2, 3, 4, 5, -6];
    private static readonly float[] _quadruples = [-7, 8, 9, 2];
    private static readonly float[] _thirdTriple = [21, 22, 23];
    private static readonly RwFrameAnimationRange[] _ranges = [new(-3, 12, 0.125f), new(8, -5, -2.5f)];
    private static readonly RwFrameAnimationRange[] _singleRange = [new(4, 7, 0.75f)];
    private static readonly int[] _originalSourceIds = [0, 26, 1, 22, 6, 2, 3, 4, 5, 7, 16, 10, 8, 9, 11, 12, 13, 14, 15, 17, 18, 19, 20, 21, 23, 24, 25, 28, 27];

    /// <summary>Zero presence retains its signed identity, but a missing inactive clump binding still refuses native preparation.</summary>
    [Fact]
    public void EmptyDeclarationPreservesIdentityAndRequiresInactiveBinding()
    {
        var clump = RwDffFile.Parse(Clump(Chunk(0x108, Words(-17, 0))));

        var animation = Assert.IsType<RwFrameAnimationData>(Assert.Single(clump.Frames).AnimationData);
        Assert.Equal(-17, animation.SourceId);
        Assert.Equal(0, animation.Presence);
        Assert.Null(animation.RuntimeValue);
        Assert.Empty(animation.FirstChannels);
        Assert.Empty(animation.SecondChannels);
        Assert.Equal("Stored DFF frame channels require the complete original inactive clump binding.",
            clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Both lists, names, distinct component widths and unnormalized values survive borrowed-buffer retirement.</summary>
    [Fact]
    public void PopulatedDeclarationRetainsBothOrderedListsAndOwnedValues()
    {
        var first = Channel(_firstName, 1, _triples, _ranges);
        var second = Channel(_secondName, 2, _quadruples, _singleRange);
        var third = Channel([], 1, _thirdTriple, []);
        var bytes = Clump(Chunk(0x108, Combine(Words(29, -2, int.MinValue, 2, 1), first, second, third)));

        var clump = RwDffFile.Parse(bytes);
        Array.Clear(bytes);

        var frame = Assert.Single(clump.Frames);
        Assert.Equal(new Vector3(11, 13, 17), frame.LocalTransform.Translation);
        Assert.Equal(-1, frame.ParentIndex);
        Assert.Equal(73, frame.Flags);
        var animation = Assert.IsType<RwFrameAnimationData>(frame.AnimationData);
        Assert.Equal(29, animation.SourceId);
        Assert.Equal(-2, animation.Presence);
        Assert.Equal(int.MinValue, animation.RuntimeValue);
        Assert.Collection(animation.FirstChannels,
            channel =>
            {
                Assert.Equal(_firstName, channel.NameBytes);
                Assert.Equal(1, channel.Type);
                Assert.Collection(channel.ThreeComponentKeys,
                    value => Assert.Equal(new Vector3(1, -2, 3), value),
                    value => Assert.Equal(new Vector3(4, 5, -6), value));
                Assert.Empty(channel.FourComponentKeys);
                Assert.Equal(_ranges, channel.Ranges);
            },
            channel =>
            {
                Assert.Equal(2, channel.Type);
                Assert.Empty(channel.ThreeComponentKeys);
                Assert.Equal(new Vector4(-7, 8, 9, 2), Assert.Single(channel.FourComponentKeys));
                Assert.Equal(new RwFrameAnimationRange(4, 7, 0.75f), Assert.Single(channel.Ranges));
            });
        var last = Assert.Single(animation.SecondChannels);
        Assert.Empty(last.NameBytes);
        Assert.Equal(new Vector3(21, 22, 23), Assert.Single(last.ThreeComponentKeys));
        Assert.Empty(last.Ranges);
        Assert.Equal(PluginReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Every physical prefix of a supported declaration fails atomically while compatibility parsing remains available.</summary>
    [Fact]
    public void EveryTruncatedPayloadRetainsCompatibilityWithoutPartialAnimation()
    {
        var payload = PopulatedPayload();
        for (var length = 0; length < payload.Length; length++)
        {
            var clump = RwDffFile.Parse(Clump(Chunk(0x108, payload[..length])));
            Assert.Null(Assert.Single(clump.Frames).AnimationData);
            Assert.Equal(PluginReason, clump.NativePreviewUnsupportedReason);
        }
    }

    /// <summary>Negative, excessive and unknown declarations cannot allocate or publish a partial channel.</summary>
    /// <param name="offset">The independently laid-out field to corrupt.</param>
    /// <param name="value">Its replacement signed word.</param>
    [Theory]
    [InlineData(12, -1)]
    [InlineData(16, int.MaxValue)]
    [InlineData(20, -1)]
    [InlineData(20, int.MaxValue)]
    [InlineData(28, 0)]
    [InlineData(28, 3)]
    [InlineData(32, -1)]
    [InlineData(32, int.MaxValue)]
    [InlineData(36, -1)]
    [InlineData(36, int.MaxValue)]
    public void InvalidCountsAndUnknownTypesDoNotPublish(int offset, int value)
    {
        var payload = PopulatedPayload();
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(offset), value);

        var clump = RwDffFile.Parse(Clump(Chunk(0x108, payload)));

        Assert.Null(Assert.Single(clump.Frames).AnimationData);
        Assert.Equal(PluginReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Extra payload bytes or a second declaration invalidate the complete typed observation.</summary>
    /// <param name="duplicate">Whether to duplicate the declaration instead of appending an opaque byte.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrailingOrDuplicateDataIsNotPartiallyPublished(bool duplicate)
    {
        var payload = PopulatedPayload();
        var extensions = duplicate
            ? Combine(Chunk(0x108, payload), Chunk(0x108, Words(-1, 0)))
            : Chunk(0x108, Combine(payload, new byte[1]));

        var clump = RwDffFile.Parse(Clump(extensions));

        Assert.Null(Assert.Single(clump.Frames).AnimationData);
        Assert.Equal(PluginReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>An earlier unsupported source keeps its diagnostic while a later complete animation is still retained.</summary>
    [Fact]
    public void EarlierDiagnosticDoesNotPreventCompleteAnimationObservation()
    {
        var clump = RwDffFile.Parse(Clump(Chunk(0x108, PopulatedPayload()), earlierUnknown: true));

        Assert.NotNull(Assert.Single(clump.Frames).AnimationData);
        Assert.Equal("DFF clump chunk 0x00004321 requires the compatibility viewer.", clump.NativePreviewUnsupportedReason);
    }

    /// <summary>A different plugin library version cannot acquire the original 0x0310 storage interpretation.</summary>
    [Fact]
    public void UnknownPluginVersionRetainsRefusalWithoutTypedData()
    {
        var plugin = Chunk(0x108, PopulatedPayload());
        BinaryPrimitives.WriteUInt32LittleEndian(plugin.AsSpan(8), 0x1803FFFF);

        var clump = RwDffFile.Parse(Clump(plugin));

        Assert.Null(Assert.Single(clump.Frames).AnimationData);
        Assert.Equal(PluginReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>A physically complete plugin extending beyond its frame-list parent is not admitted as complete data.</summary>
    [Fact]
    public void ShortFrameListParentPreservesCompatibilityButNotAnimation()
    {
        var bytes = Clump(Chunk(0x108, PopulatedPayload()));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(32));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(32), size - 1);

        var clump = RwDffFile.Parse(bytes);

        Assert.Null(Assert.Single(clump.Frames).AnimationData);
        Assert.Equal(PluginReason, clump.NativePreviewUnsupportedReason);
    }

    /// <summary>The hash-bound original SKN retains every declaration under its complete fresh inactive binding.</summary>
    [Fact]
    public void OriginalSkaterRetainsAllSourceFrameDeclarations()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original THPS3 Sample/Builds is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, BuildName, "SKATE3", "pre", "cas_male", "models", "skater_m", "skater_m.skn");
        Assert.SkipWhen(!File.Exists(path), "Original THPS3 cas_male skater_m.skn is unavailable.");
        var bytes = File.ReadAllBytes(path);
        Assert.Equal("DB56BFBC17E0772E7B3C1DD03D9C0CE5863A2723C714525B325F6533779F99B6",
            Convert.ToHexString(SHA256.HashData(bytes)));

        var clump = RwDffFile.Parse(bytes);

        Assert.Equal(73, clump.Frames.Length);
        Assert.All(clump.Frames, frame => Assert.NotNull(frame.AnimationData));
        Assert.Equal(44, clump.Frames.Count(frame => frame.AnimationData!.Presence == 0));
        var populated = clump.Frames.Select(frame => frame.AnimationData!).Where(value => value.Presence != 0).ToArray();
        Assert.Equal(29, populated.Length);
        Assert.Equal(_originalSourceIds, populated.Select(value => value.SourceId));
        Assert.All(populated, animation =>
        {
            Assert.Equal(0, animation.RuntimeValue);
            var first = Assert.Single(animation.FirstChannels);
            Assert.Equal(1, first.Type);
            Assert.Equal("64656661756C7400", Convert.ToHexString(first.NameBytes));
            Assert.Equal(2, first.ThreeComponentKeys.Count);
            Assert.Empty(first.FourComponentKeys);
            var second = Assert.Single(animation.SecondChannels);
            Assert.Equal(2, second.Type);
            Assert.Equal(first.NameBytes, second.NameBytes);
            Assert.Equal(2, second.FourComponentKeys.Count);
            Assert.Empty(second.ThreeComponentKeys);
            Assert.Equal(new RwFrameAnimationRange(0, 1, BitConverter.Int32BitsToSingle(0x3D088889)), Assert.Single(first.Ranges));
            Assert.Equal(first.Ranges, second.Ranges);
        });
        var sourceRoot = populated[0];
        var rootKeys = Assert.Single(sourceRoot.FirstChannels).ThreeComponentKeys;
        Assert.Equal(0, BitConverter.SingleToInt32Bits(rootKeys[0].X));
        Assert.Equal(0x3261CFC4, BitConverter.SingleToInt32Bits(rootKeys[0].Y));
        Assert.Equal(unchecked((int)0xB38C4E34), BitConverter.SingleToInt32Bits(rootKeys[0].Z));
        Assert.Equal(rootKeys[0], rootKeys[1]);
        Assert.All(Assert.Single(sourceRoot.SecondChannels).FourComponentKeys,
            value => Assert.Equal(new Vector4(0, 0, 0, 1), value));
        Assert.Null(clump.NativePreviewUnsupportedReason);
        var metadata = Assert.IsType<RwFreshPs2ClumpMetadata>(clump.FreshPs2Metadata);
        Assert.True(metadata.HasInactiveFrameCatalog);
        Assert.Equal(0x2C9BCBAFu, metadata.CatalogKey);
    }

    /// <summary>Builds a complete two-list declaration with a four-byte name and fixed field offsets for corruptions.</summary>
    /// <returns>The authored complete payload, independent of the parser.</returns>
    private static byte[] PopulatedPayload() => Combine(Words(3, 1, 7, 1, 1),
        Channel(_firstName, 1, _triples, _ranges), Channel([], 2, _quadruples, []));

    /// <summary>Encodes one source channel using literal vector widths and two-word/float range records.</summary>
    /// <param name="name">Exact authored name bytes.</param>
    /// <param name="type">The source storage type.</param>
    /// <param name="values">The flat authored float components.</param>
    /// <param name="ranges">The complete authored second key list.</param>
    /// <returns>One complete channel record.</returns>
    private static byte[] Channel(byte[] name, int type, float[] values, RwFrameAnimationRange[] ranges)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(name.Length);
        writer.Write(name);
        writer.Write(type);
        writer.Write(values.Length / (type == 1 ? 3 : 4));
        writer.Write(ranges.Length);
        foreach (var value in values)
        {
            writer.Write(value);
        }
        foreach (var range in ranges)
        {
            writer.Write(range.FirstValue);
            writer.Write(range.SecondValue);
            writer.Write(range.Scalar);
        }
        return stream.ToArray();
    }

    /// <summary>Builds a one-frame source with separately controllable extension bytes and diagnostic precedence.</summary>
    /// <param name="plugins">The complete physical frame extension payload.</param>
    /// <param name="earlierUnknown">Whether an earlier clump child must keep diagnostic precedence.</param>
    /// <returns>A complete DFF input with intentionally absent geometry and atomics.</returns>
    private static byte[] Clump(byte[] plugins, bool earlierUnknown = false)
    {
        var frame = new byte[56];
        BinaryPrimitives.WriteSingleLittleEndian(frame, 1);
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(16), 1);
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(32), 1);
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(36), 11);
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(40), 13);
        BinaryPrimitives.WriteSingleLittleEndian(frame.AsSpan(44), 17);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(48), -1);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(52), 73);
        return Chunk(0x10, Combine(Chunk(1, Words(0)), earlierUnknown ? Chunk(0x4321, []) : [],
            Chunk(0x0E, Combine(Chunk(1, Combine(Words(1), frame)), Chunk(3, plugins)))));
    }

    /// <summary>Encodes little-endian signed source words.</summary>
    /// <param name="values">The exact source values.</param>
    /// <returns>Their independent serialized representation.</returns>
    private static byte[] Words(params int[] values)
    {
        var data = new byte[values.Length * 4];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(index * 4), values[index]);
        }
        return data;
    }

    /// <summary>Encodes a complete RenderWare chunk with a literal original version.</summary>
    /// <param name="type">The source chunk type.</param>
    /// <param name="payload">Its complete physical payload.</param>
    /// <returns>The independently encoded chunk.</returns>
    private static byte[] Chunk(uint type, byte[] payload)
    {
        var data = new byte[12 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, type);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 0x0310);
        payload.CopyTo(data, 12);
        return data;
    }

    /// <summary>Concatenates independent fixture fragments in source order.</summary>
    /// <param name="parts">The exact fragments.</param>
    /// <returns>One new fixture buffer.</returns>
    private static byte[] Combine(params byte[][] parts)
    {
        var data = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(data, offset);
            offset += part.Length;
        }
        return data;
    }
}
