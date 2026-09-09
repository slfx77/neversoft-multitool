using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8PoseFileTests(TestPaths paths)
{
    [Theory]
    [InlineData(5, 28)]
    [InlineData(6, 31)]
    [InlineData(8, 36)]
    public void PackedAnglesRadialsMirrorsAndUnusedBitsRetainExactSourceValues(int width, int stride)
    {
        var resources = Fixture(width);
        var file = P8PoseFile.Parse(resources, 57, width, stride, TestContext.Current.CancellationToken);
        var pose = file.Data.Poses[0];
        Assert.Equal(25, file.Data.JointDefinitions.Count);
        Assert.Equal(2, file.Data.Poses.Count);
        var joint = pose.Joints[24];
        Assert.Equal(24, joint.AngleCode);
        Assert.Equal((24 * (1 << (8 - width)) * 360) >> 8, joint.AngleDegrees);
        Assert.Equal(256, joint.RadialNormalized256);
        Assert.Equal(7, joint.RadialCode);
        Assert.Null(pose.Joints[6].AngleCode);
        Assert.Null(pose.Joints[13].RadialCode);
        Assert.Equal(0, file.Data.JointDefinitions[6].AngleBitWidth);
        Assert.Equal((stride - 13) * 8, file.Data.JointDefinitions[0].RadialBitOffset);
        Assert.Equal((1 << pose.AnglePaddingBits) - 1, pose.AnglePaddingCode);
        Assert.Equal(1, pose.RadialPaddingBits);
        Assert.Equal(1, pose.RadialPaddingCode);
        Assert.Equal(Hash(resources[53].AsSpan(0, stride)), pose.Sha256);
        Assert.All(file.Data.Resources, item => Assert.Equal(Hash(resources[item.Id]), item.Sha256));
    }

    [Fact]
    public void ClipsPreserveNonmonotonicPhaseOrderSelectorsAndOmittedFinalKeySelectors()
    {
        var data = P8PoseFile.Parse(Fixture(), 57, 5, 28, TestContext.Current.CancellationToken).Data;
        var clip = data.Clips[0];
        Assert.Equal([0, 32767, 65535, 29125, 29125], clip.Keys.Select(key => key.Phase));
        Assert.True(clip.NonmonotonicPhases);
        Assert.False(clip.UnverifiedPhaseMode);
        Assert.Equal((9, 450, -2, 3),
            (clip.DurationUnits50Ms, clip.DefaultDurationMilliseconds, clip.DisplacementXUnits10,
                clip.DisplacementYUnits10));
        Assert.Equal("fe03", clip.HeaderHex);
        Assert.Empty(clip.Keys[^1].Selectors);
        Assert.Equal("", clip.Keys[^1].SelectorsHex);
        Assert.Equal(23, clip.Keys[0].Selectors.Count);
        Assert.Equal(new P8PoseSelector(0, 9, 1, true), clip.Keys[0].Selectors[0]);
        Assert.Equal(new P8PoseSelector(1, 8, 0, true), clip.Keys[0].Selectors[1]);
        Assert.Equal(24, clip.Keys[0].Selectors[^1].Joint);
        Assert.All(data.Clips[1].Keys, key => Assert.Equal(23, key.Selectors.Count));
        Assert.Equal(0, data.Clips[1].Mode);
        var raw = Fixture();
        raw[55][0] = (byte)((raw[55][0] & 0xf0) | 1);
        Assert.True(P8PoseFile.Parse(raw, 57, 5, 28, TestContext.Current.CancellationToken).Data.Clips[0].UnverifiedPhaseMode);
    }

    [Fact]
    public void PathsResolveDefaultsAndPreserveRepeatMirrorDurationAndSignedDeltaOverrides()
    {
        var data = P8PoseFile.Parse(Fixture(), 57, 5, 28, TestContext.Current.CancellationToken).Data;
        Assert.Equal(5, data.Levels.Count);
        var strip = Assert.Single(data.Levels[0].Strips);
        var first = strip.Segments[0];
        Assert.Equal((450, 100, 550, 100, 200, 80, 230),
            (first.DurationMilliseconds, first.StartMilliseconds, first.EndMilliseconds, first.StartX, first.StartY,
                first.EndX, first.EndY));
        Assert.Null(first.DurationOverrideUnits50Ms);
        Assert.Equal(2, first.StartOverrideUnits50Ms);
        var second = strip.Segments[1];
        Assert.True(second.MirrorX);
        Assert.Equal(4, second.Repetitions);
        Assert.Equal(7, second.DurationOverrideUnits50Ms);
        Assert.Null(second.StartOverrideUnits50Ms);
        Assert.Null(second.PositionOverrideXUnits10);
        Assert.Equal((-3, 258, 350, 550, 900, 130, 2930),
            (second.ExtraDisplacementXUnits10, second.ExtraDisplacementYUnits10, second.DurationMilliseconds,
                second.StartMilliseconds, second.EndMilliseconds, second.EndX, second.EndY));
        var ragdoll = strip.Segments[2];
        Assert.Null(ragdoll.ClipOffset);
        Assert.Equal((-5, -20), (ragdoll.ExtraAngle, ragdoll.ExtraOffset));
        Assert.Equal((7, 150, 200),
            (strip.Intervals[0].Flags, strip.Intervals[0].StartMilliseconds, strip.Intervals[0].DurationMilliseconds));
        Assert.Equal("0211aa", strip.Events[0].PayloadHex);
        Assert.Equal("1234", strip.Events[1].PayloadHex);
        Assert.Equal("03000002000a0014", first.RawHex);
    }

    [Theory]
    [InlineData("hierarchy")]
    [InlineData("zero-radial")]
    [InlineData("frame-truncated")]
    [InlineData("clip-gap")]
    [InlineData("clip-pose")]
    [InlineData("clip-truncated")]
    [InlineData("clip-duration")]
    [InlineData("path-clip")]
    [InlineData("path-offset")]
    [InlineData("path-trailing")]
    public void MalformedReferencesFieldsAndBoundariesReject(string failure)
    {
        var data = Fixture();
        Assert.Equal(2, P8PoseFile.Parse(data, 57, 5, 28, TestContext.Current.CancellationToken).Data.Poses.Count);
        switch (failure)
        {
            case "hierarchy": data[49][2] = 1; break;
            case "zero-radial": data[50][2] = 1; break;
            case "frame-truncated": data[53] = data[53][..^1]; break;
            case "clip-gap": data[54][1] = 1; break;
            case "clip-pose": data[55][5] = 127; break;
            case "clip-truncated": data[55] = data[55][..^1]; break;
            case "clip-duration": data[55][2] = 0; break;
            case "path-clip": data[57][12] = 255; break;
            case "path-offset": data[57][5] = 11; break;
            case "path-trailing": data[57] = [.. data[57], 0]; break;
        }

        Assert.Throws<InvalidDataException>(() => P8PoseFile.Parse(data, 57, 5, 28, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void PoseAndAggregatePathBudgetsRejectBeforeUnboundedRetentionAndCancellationPrecedesInput()
    {
        var data = Fixture();
        data[53] = Enumerable.Range(0, 1025).SelectMany(_ => data[53].Take(28)).ToArray();
        Assert.Throws<InvalidDataException>(() => P8PoseFile.Parse(data, 57, 5, 28, TestContext.Current.CancellationToken));
        data = Fixture();
        data[57] = Level(Enumerable.Repeat(new byte[] { 0, 3 }, 8193).SelectMany(item => item).ToArray());
        var error = Assert.Throws<InvalidDataException>(() => P8PoseFile.Parse(data, 57, 5, 28, TestContext.Current.CancellationToken));
        Assert.Contains("budget", error.Message);
        Assert.Throws<OperationCanceledException>(() =>
            P8PoseFile.Parse(new Dictionary<int, byte[]>(), 57, 5, 28, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => P8PoseFile.Read("unopened.jar", new CancellationToken(true)));
    }

    [Fact]
    public void All88OriginalPackagesMatchIndependentCompletePoseClipPathAndResourceData()
    {
        var directory = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (J2ME - Variants)",
            "Variants");
        Assert.SkipWhen(!Directory.Exists(directory), "Mobile corpus unavailable.");
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var poses = 0;
        var clips = 0;
        var keys = 0;
        var levels = 0;
        var segments = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "original.jar", SearchOption.AllDirectories))
        {
            var package = Path.GetFileName(Path.GetDirectoryName(path))!;
            Assert.Equal(package, Hash(File.ReadAllBytes(path)));
            var file = P8PoseFile.Read(path, TestContext.Current.CancellationToken);
            var data = file.Data;
            Assert.NotNull(file.Profile);
            Assert.Equal(10, data.Resources.Count);
            Assert.All(data.Resources, item =>
            {
                Assert.NotNull(item.Archive);
                Assert.True(item.ArchiveOffset >= 5);
            });
            Assert.Equal([0, 32767, 65535, 29125, 29125],
                data.Clips.Single(clip => clip.Offset == data.ClipReferences[25].ClipOffset).Keys
                    .Select(key => key.Phase));
            poses += data.Poses.Count;
            clips += data.Clips.Count;
            keys += data.Clips.Sum(clip => clip.Keys.Count);
            levels += data.Levels.Count;
            segments += data.Levels.Sum(level => level.Strips.Sum(strip => strip.Segments.Count));
            hashes.Add(package, CanonicalHash(data));
        }

        Assert.Equal(88, hashes.Count);
        Assert.Equal((27192, 10120, 39688, 440, 72424), (poses, clips, keys, levels, segments));
        Assert.Equal("42c89baacad63f9310482afacc40594adbdd2ee7701422c7cbcd2d09980b9978",
            Hash(Encoding.UTF8.GetBytes(string.Join('\n', hashes.Select(pair => pair.Key + "\t" + pair.Value)))));
    }

    internal static string CanonicalHash(P8PoseData data)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(data, P8PoseJsonContext.Default.P8PoseData));
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(document.RootElement, writer);
        }

        return Hash(buffer.ToArray());

        static void Write(JsonElement element, Utf8JsonWriter writer)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(property.Value, writer);
                }

                writer.WriteEndObject();
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    Write(item, writer);
                }

                writer.WriteEndArray();
            }
            else
            {
                element.WriteTo(writer);
            }
        }
    }

    internal static Dictionary<int, byte[]> Fixture(int width = 5)
    {
        int[] maxima =
            [400, 13, 27, 27, 15, 20, 13, 47, 19, 30, 47, 43, 30, 19, 220, 43, 22, 30, 25, 220, 22, 25, 15, 40, 15];
        var hierarchy = new List<byte>();
        var lengths = new List<byte>();
        var pose = new List<int>();
        for (var i = 0; i < 25; i++)
        {
            hierarchy.Add(i switch { 0 => (byte)255, 13 => (byte)3, _ => (byte)0 });
            hierarchy.Add(i switch { 6 => (byte)1, 13 => (byte)8, _ => (byte)255 });
            if (i == 0)
            {
                lengths.Add((byte)(maxima[i] >> 8));
            }

            lengths.Add((byte)maxima[i]);
            if (i is not (6 or 13))
            {
                AddBits(i, width);
            }
        }

        while (pose.Count % 8 != 0)
        {
            pose.Add(1);
        }

        for (var i = 0; i < 25; i++)
        {
            if (i is 6 or 13)
            {
                continue;
            }

            var bits = 0;
            for (var value = maxima[i]; value > 1; value >>= 1)
            {
                bits++;
            }

            AddBits((1 << bits) - 1, bits);
        }

        while (pose.Count % 8 != 0)
        {
            pose.Add(1);
        }

        var frame = Enumerable.Range(0, pose.Count / 8).Select(index =>
            (byte)pose.Skip(index * 8).Take(8).Aggregate(0, (value, bit) => value * 2 + bit)).ToArray();
        var clips = new List<byte> { 0x52, 5, 9, 254, 3 };
        int[] phases = [0, 32767, 65535, 29125, 29125];
        for (var index = 0; index < phases.Length; index++)
        {
            Key(index & 1, phases[index], index != phases.Length - 1);
        }

        var second = clips.Count;
        clips.AddRange([0, 2, 4]);
        Key(0, 0, true);
        Key(1, 32767, true);
        byte[] segments = [3, 0, 0, 2, 0, 10, 0, 20, 3, 255, 7, 250, 3, 2, 2, 35, 1, 255, 255, 254];
        var result = new Dictionary<int, byte[]>
        {
            [49] = hierarchy.ToArray(),
            [50] = lengths.ToArray(),
            [53] = [.. frame, .. frame],
            [54] = [0, 0, (byte)(second >> 8), (byte)second],
            [55] = clips.ToArray()
        };
        for (var level = 0; level < 5; level++)
        {
            result[57 + level] = Level(segments);
        }

        return result;

        void AddBits(int value, int count)
        {
            for (var bit = count - 1; bit >= 0; bit--)
            {
                pose.Add((value >> bit) & 1);
            }
        }

        void Key(int id, int phase, bool selectors)
        {
            clips.AddRange([(byte)(id >> 8), (byte)id, (byte)(phase >> 8), (byte)phase]);
            if (selectors)
            {
                clips.AddRange([0x98, 0x76, 0x54, 0x32, 0x10, 0xfe, 0xdc, 0xba, 0x98, 0x76, 0x54, 0x32]);
            }
        }
    }

    private static byte[] Level(byte[] segments)
    {
        var result = new byte[12 + segments.Length + 5 + 13];
        result[1] = 100;
        result[2] = 1;
        result[3] = 2;
        int[] bounds = [12, 12 + segments.Length, 17 + segments.Length, result.Length];
        for (var i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4 + i * 2), (ushort)bounds[i]);
        }

        segments.CopyTo(result, 12);
        new byte[] { 7, 0, 3, 0, 4, 0, 0, 5, 2, 2, 0x11, 0xaa, 5, 0, 8, 1, 0x12, 0x34 }.CopyTo(result, bounds[1]);
        return result;
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}