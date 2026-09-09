using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacActorSceneTests(TestPaths paths)
{
    private static readonly int[] ZeroCoordinates = [0, 0];
    private static readonly int[] ExpectedPhase = [1, 5];
    private static readonly int[] ExpectedNegativePhase = [15, 15];

    [CorpusFact]
    public void EveryAuthoredGameplayStartAndExplicitAlternatePoseMatchesIndependentOriginalReference()
    {
        var token = TestContext.Current.CancellationToken;
        var prc = ZodiacCorpus.ReadPrc(paths);
        var archive = ZodiacProjectionTests.ReadArchive(paths);
        var assets = ZodiacActorScene.Load(prc, archive, token);
        var arm = ZodiacNativeData.Parse(prc, token).ArmImage;
        Assert.NotNull(paths.GoldenFilesDir);
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir, "ZodiacActorScenes.json")));
        var count = 0;
        var lookaheads = 0;
        var covered = 0;
        var statuses = new Dictionary<string, int>();
        foreach (var row in golden.RootElement.GetProperty("rows").EnumerateArray()
                     .Concat(golden.RootElement.GetProperty("extras").EnumerateArray()))
        {
            var result = assets.Render(ReadOptions(row.GetProperty("options")), token);
            var actual = result.Metadata;
            Assert.Equal(row.GetProperty("poseSha256").GetString(), PoseHash(actual.Pose));
            Assert.Equal(row.GetProperty("actorRgbaSha256").GetString(), Hash(result.ActorRgba));
            Assert.Equal(row.GetProperty("maskSha256").GetString(), Hash(result.Mask));
            Assert.Equal(row.GetProperty("visibleActorRgbaSha256").GetString(), Hash(result.VisibleActorRgba));
            Assert.Equal(Ints(row.GetProperty("visualPosition")),
                new[] { actual.VisualPosition.X, actual.VisualPosition.Y, actual.VisualPosition.Z });
            Assert.Equal(row.GetProperty("projection").GetProperty("fixed_u").GetInt32(), actual.Projection.FixedU);
            Assert.Equal(row.GetProperty("projection").GetProperty("fixed_v").GetInt32(), actual.Projection.FixedV);
            Assert.Equal(row.GetProperty("projection").GetProperty("fixed_depth").GetInt32(),
                actual.Projection.FixedDepth);
            Assert.Equal(row.GetProperty("coveredActorPixels").GetInt32(), actual.CoveredActorPixels);
            if (row.TryGetProperty("start", out var start))
            {
                Assert.NotNull(actual.SelectedStart);
                Assert.Equal(Convert.FromHexString(start.GetProperty("rawHex").GetString()!),
                    actual.SelectedStart.Data);
                Assert.Equal(start.GetProperty("index").GetInt32(), actual.SelectedStart.Index);
                Assert.Equal(start.GetProperty("offset").GetInt32(), actual.SelectedStart.Offset);
                covered += actual.CoveredActorPixels;
                statuses[actual.Occlusion.Status] = statuses.GetValueOrDefault(actual.Occlusion.Status) + 1;
            }
            else
            {
                Assert.Null(actual.SelectedStart);
                Assert.Equal(row.GetProperty("textureRgbaSha256").GetString(), Hash(result.TextureRgba));
                Assert.Equal(1, actual.SelectedGates[4]);
                Assert.Equal(0, actual.SelectedGates[5]);
            }

            var mask = row.GetProperty("occlusion");
            Assert.Equal(mask.GetProperty("status").GetString(), actual.Occlusion.Status);
            Assert.Equal(
                mask.GetProperty("selectedObject").ValueKind == JsonValueKind.Null
                    ? null
                    : mask.GetProperty("selectedObject").GetInt32(), actual.Occlusion.SelectedObject);
            foreach (var (name, values) in new[]
                     {
                         ("topLeft", actual.Occlusion.TopLeft), ("alignedTopLeft", actual.Occlusion.AlignedTopLeft),
                         ("phase", actual.Occlusion.Phase), ("cell", actual.Occlusion.Cell)
                     })
            {
                Assert.Equal(Ints(mask.GetProperty(name)), values);
            }

            Assert.Equal(80, actual.Occlusion.LookupSize);
            Assert.Equal(mask.GetProperty("u").GetInt32(), actual.Occlusion.U);
            Assert.Equal(mask.GetProperty("depth").GetInt32(), actual.Occlusion.Depth);
            var decisions = mask.GetProperty("visited").EnumerateArray().ToArray();
            Assert.Equal(decisions.Length, actual.Occlusion.Visited.Length);
            for (var index = 0; index < decisions.Length; index++)
            {
                var expected = decisions[index];
                var decision = actual.Occlusion.Visited[index];
                Assert.Equal(expected.GetProperty("index").GetInt32(), decision.ObjectIndex);
                Assert.Equal(expected.GetProperty("gateIndex").GetInt32(), decision.GateIndex);
                Assert.Equal(expected.GetProperty("enabled").GetBoolean(), decision.Enabled);
                Assert.Equal(expected.GetProperty("profileRelativeOffset").GetInt32(), decision.ProfileRelativeOffset);
                Assert.Equal(expected.GetProperty("predicate").GetString(), decision.Predicate);
                Assert.Equal(Convert.FromHexString(expected.GetProperty("rawHex").GetString()!), decision.Data);
                Assert.Equal(arm.AsSpan(decision.ProfileOffset, decision.ProfileData.Length).ToArray(),
                    decision.ProfileData);
                if (expected.GetProperty("lookahead").ValueKind == JsonValueKind.Null)
                {
                    Assert.Null(decision.Lookahead);
                }
                else
                {
                    var extra = expected.GetProperty("lookahead");
                    Assert.NotNull(decision.Lookahead);
                    Assert.Equal(extra.GetProperty("offset").GetInt32(), decision.Lookahead.Offset);
                    Assert.Equal(Convert.FromHexString(extra.GetProperty("rawHex").GetString()!),
                        decision.Lookahead.Data);
                    Assert.Equal(arm.AsSpan(decision.Lookahead.Offset, 4).ToArray(), decision.Lookahead.Data);
                    Assert.Equal(extra.GetProperty("deltaU").GetInt32(), decision.Lookahead.DeltaU);
                    Assert.Equal(extra.GetProperty("deltaV").GetInt32(), decision.Lookahead.DeltaV);
                    if (row.TryGetProperty("start", out _))
                    {
                        lookaheads++;
                    }
                }
            }

            Assert.Equal(arm.AsSpan(actual.Starts.Offset, actual.Starts.Data.Length).ToArray(), actual.Starts.Data);
            count++;
        }

        Assert.Equal(78, count);
        Assert.Equal(29, lookaheads);
        Assert.Equal(191, covered);
        Assert.Equal(44, statuses["selected"]);
        Assert.Equal(25, statuses["no-passing-object"]);
        Assert.Equal(6, statuses["empty-cell"]);
        Assert.Equal(76, Enumerable.Range(0, 9).Sum(index => assets.ReadStarts(index).Records.Length));
        foreach (var level in new[] { 0, 1, 2, 3, 4, 5, 6, 8 })
        {
            foreach (var mask in new uint[] { 1, 2 })
            {
                var expected = assets.ReadStarts(level).Records.First(record => (record.Flags & mask) != 0);
                var actual = assets.Render(new ZodiacActorScene.Options(level, mask), token).Metadata;
                Assert.Equal(expected.Index, actual.SelectedStart!.Index);
                Assert.Equal(expected.RawPosition, actual.RawPosition);
                Assert.Equal(expected.Heading, actual.Heading);
            }
        }
    }

    [Fact]
    public void BoundedLiteralLookaheadPreservesOwnedEndExtraEndAndPhysicalPoolBoundary()
    {
        var own = new byte[10];
        BinaryPrimitives.WriteInt16LittleEndian(own, 2);
        BinaryPrimitives.WriteInt16LittleEndian(own.AsSpan(6), 10);
        BinaryPrimitives.WriteInt16LittleEndian(own.AsSpan(8), 10);
        var bytes = own.Concat(new byte[] { 4, 0, 248, 255 }).ToArray();
        var profile = new ZodiacNativeData.DepthProfile(0, 100, 0, 0, [new ZodiacNativeData.DepthStep(10, 10)], own);
        var pool = new ZodiacNativeData.Block("depth", 100, bytes.Length, false, bytes);
        Assert.Equal((true, true, (ZodiacActorScene.Lookahead?)null),
            ZodiacActorScene.EvaluateProfile(profile, pool, 9, 9));
        var start = ZodiacActorScene.EvaluateProfile(profile, pool, 10, 10);
        Assert.True(start.Available);
        Assert.True(start.Passes);
        Assert.NotNull(start.Lookahead);
        Assert.Equal(110, start.Lookahead.Offset);
        Assert.Equal(new byte[] { 4, 0, 248, 255 }, start.Lookahead.Data);
        Assert.False(ZodiacActorScene.EvaluateProfile(profile, pool, 12, 5).Passes);
        Assert.True(ZodiacActorScene.EvaluateProfile(profile, pool, 13, 10).Passes);
        var end = ZodiacActorScene.EvaluateProfile(profile, pool, 14, 1000);
        Assert.True(end.Available);
        Assert.False(end.Passes);
        Assert.NotNull(end.Lookahead);
        var boundary = ZodiacActorScene.EvaluateProfile(profile, pool with { Data = bytes[..13] }, 10, 10);
        Assert.False(boundary.Available);
        Assert.Null(boundary.Lookahead);
        Assert.Equal((true, false, (ZodiacActorScene.Lookahead?)null),
            ZodiacActorScene.EvaluateProfile(profile, null, -1, 999));
    }

    [Fact]
    public void MaskSelectionUsesOneEnabledObjectNativeAlignedCellAndExplicitGridStride()
    {
        var mask = SyntheticMask();
        var gates = ZodiacActorScene.CreateInitializerGates();
        var (result, coverage) = ZodiacActorScene.SelectMask(mask, 1, 5, 1, 0, gates, TestContext.Current.CancellationToken);
        Assert.Equal("selected", result.Status);
        Assert.Equal(1, result.SelectedObject);
        Assert.Equal(ZeroCoordinates, result.AlignedTopLeft);
        Assert.Equal(ExpectedPhase, result.Phase);
        Assert.Equal(ZeroCoordinates, result.Cell);
        Assert.Equal(80, result.LookupSize);
        Assert.Equal(["disabled", "true"], result.Visited.Select(item => item.Predicate));
        Assert.Equal(240, coverage.Count(value => value != 0));
        for (var y = 0; y < 64; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                Assert.Equal(x < 15 && y is >= 27 and < 43 ? 255 : 0, coverage[y * 64 + x]);
            }
        }

        var negative = ZodiacActorScene.SelectMask(mask, -1, 63, 1, 0, gates, TestContext.Current.CancellationToken).Result;
        Assert.Equal(new[] { -16, 48 }, negative.AlignedTopLeft);
        Assert.Equal(ZeroCoordinates, negative.Cell);
        Assert.Equal(ExpectedNegativePhase, negative.Phase);
        Assert.Equal("outside-map", ZodiacActorScene.SelectMask(mask, -100, 0, 1, 0, gates, TestContext.Current.CancellationToken).Result.Status);
        BinaryPrimitives.WriteUInt16LittleEndian(mask.Blocks[0].Data, 0x8000);
        Assert.Equal("empty-cell", ZodiacActorScene.SelectMask(mask, 1, 5, 1, 0, gates, TestContext.Current.CancellationToken).Result.Status);
    }

    [Fact]
    public void UnavailableMaskStopsBeforeLaterPassingRecordAndKeepsFullUnoccludedLayer()
    {
        var mask = SyntheticMask();
        var gates = ZodiacActorScene.CreateInitializerGates();
        gates[1] = 1;
        var (result, coverage) = ZodiacActorScene.SelectMask(mask, 1, 5, 101, 0, gates, TestContext.Current.CancellationToken);
        Assert.Equal("unavailable-final-lookahead", result.Status);
        Assert.Single(result.Visited);
        Assert.Null(result.SelectedObject);
        Assert.All(coverage, pixel => Assert.Equal(0, pixel));
    }

    [Fact]
    public void NativeProjectionSeparatesSignedRigidFloorAndUsesExplicitVisualStateColumn()
    {
        // Two +0.75-pixel contributions round to 0 individually; their sum would round to 1.
        int[] matrix = [1 << 22, 0, 0, 0, 1 << 22, 0, 0, 0, 1 << 22];
        var separate = ZodiacActorScene.ProjectVertex(matrix, [3, -3, 0]);
        Assert.Equal(new[] { 0, -1, 0 }, separate);
        Assert.Equal(new[] { 1, -2, 0 }, ZodiacActorScene.ProjectVertex(matrix, [6, -6, 0]));
        const int q = 1 << 30;
        int[] orientation = [0, q, 0, 0, 0, q, -q, 0, 0];
        Assert.Equal(new ZodiacNativeData.Point(11, 22 + 0x600, 33),
            ZodiacActorScene.ComputeVisualPosition(new ZodiacNativeData.Point(11, 22, 33), orientation, 0));
        Assert.Equal(new ZodiacNativeData.Point(11, 22, 33 + 0x600),
            ZodiacActorScene.ComputeVisualPosition(new ZodiacNativeData.Point(11, 22, 33), orientation, 4));
    }

    [CorpusFact]
    public void GatedAssetsRejectMutatedArmAndInvalidSelectionsBeforeRendering()
    {
        var token = TestContext.Current.CancellationToken;
        var prc = ZodiacCorpus.ReadPrc(paths);
        var archive = ZodiacProjectionTests.ReadArchive(paths);
        var assets = ZodiacActorScene.Load(prc, archive, token);
        Assert.Throws<ArgumentOutOfRangeException>(() => assets.Render(new ZodiacActorScene.Options(7), token));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            assets.Render(new ZodiacActorScene.Options(Frame: 5844), token));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            assets.Render(new ZodiacActorScene.Options(Outfit: 36), token));
        Assert.Throws<ArgumentException>(() =>
            assets.Render(new ZodiacActorScene.Options(RawPosition: new ZodiacNativeData.Point(1, 2, 3)), token));
        Assert.Throws<ArgumentException>(() =>
            assets.Render(new ZodiacActorScene.Options(GateOverrides: new Dictionary<int, byte> { [32] = 1 }), token));
        var source = ZodiacNativeData.Parse(prc, token);
        source.ArmImage[0x91194] ^= 1;
        Assert.Throws<NotSupportedException>(() =>
            ZodiacActorScene.Load(ZodiacNativeFixture.Prc(source.ArmImage), archive, token));
        var copy = assets.ReadStarts(0);
        copy.Records[0] = copy.Records[0] with { Heading = 0 };
        Assert.Equal(126, assets.Render(new ZodiacActorScene.Options(), token).Metadata.Heading);
    }

    [Fact]
    public void CancellationAndCanvasBudgetApplyBeforeAllocationOrMaskWork()
    {
        Assert.Throws<ArgumentNullException>(() => ZodiacActorScene.Load(null!, [], TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => ZodiacActorScene.Load([], null!, TestContext.Current.CancellationToken));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => ZodiacActorScene.Load([], [], cancelled.Token));
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacActorScene.SelectMask(SyntheticMask(), 0, 0, 0, 0, ZodiacActorScene.CreateInitializerGates(),
                cancelled.Token));
        Assert.Throws<InvalidDataException>(() => ZodiacActorScene.Composite(10000, 10000, [], null!, TestContext.Current.CancellationToken));
    }

    internal static ZodiacActorScene.Options ReadOptions(JsonElement row)
    {
        ZodiacNativeData.Point? position = row.TryGetProperty("rawPosition", out var stored)
            ? new ZodiacNativeData.Point(Ints(stored)[0], Ints(stored)[1], Ints(stored)[2])
            : null;
        return new ZodiacActorScene.Options(row.GetProperty("level").GetInt32(), 1,
            row.TryGetProperty("startIndex", out var index) ? index.GetInt32() : null,
            position, row.TryGetProperty("heading", out var heading) ? (byte)heading.GetInt32() : null,
            row.GetProperty("frame").GetInt32(), row.GetProperty("outfit").GetInt32(),
            row.GetProperty("board").GetInt32(),
            (byte)row.GetProperty("actorState").GetInt32(), row.TryGetProperty("gateOverrides", out var gates)
                ? gates.EnumerateObject().ToDictionary(pair => int.Parse(pair.Name, CultureInfo.InvariantCulture),
                    pair => (byte)pair.Value.GetInt32())
                : null);
    }

    internal static string PoseHash(ZodiacActorScene.Pose pose)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        void WriteInts(params int[] values)
        {
            foreach (var value in values)
            {
                writer.Write(value);
            }
        }

        WriteInts(pose.Frame, pose.FrameOffset);
        writer.Write(pose.FrameHeader);
        WriteInts(pose.OrientationQ30);
        WriteInts(pose.RasterMatrix);
        WriteInts(pose.RasterOrigin);
        WriteInts(pose.Parts.Length);
        foreach (var part in pose.Parts)
        {
            WriteInts(part.PartIndex, part.SourceOffset, part.Alternate ? 1 : 0, part.RigidPose?.Offset ?? -1);
            WriteInts(part.RigidPose?.Translation ?? [0, 0, 0]);
            WriteInts(part.RigidPose?.Opaque ?? 0, unchecked((int)(part.RigidPose?.PackedRotation ?? 0)));
            WriteInts(part.RasterMatrix);
            WriteInts(part.RasterOrigin);
            WriteInts(part.Vertices.Count);
            foreach (var vertex in part.Vertices)
            {
                WriteInts(vertex);
            }
        }

        WriteInts(pose.Faces.Length);
        foreach (var face in pose.Faces)
        {
            WriteInts(face.PartIndex, face.PartFaceIndex, face.SourceOffset);
            writer.Write(face.Data);
            foreach (var corner in face.Corners)
            {
                WriteInts(corner);
            }

            WriteInts(face.Area, face.Depth, face.Culled ? 1 : 0);
        }

        WriteInts(pose.DrawOrder.Length);
        WriteInts(pose.DrawOrder);
        writer.Flush();
        return Hash(stream.ToArray());
    }

    private static ZodiacNativeData.Occlusion SyntheticMask()
    {
        var map = new byte[8];
        var records = new byte[24];
        for (var index = 0; index < 2; index++)
        {
            var at = index * 12;
            records[at + 2] = 64;
            records[at + 3] = 64;
            records[at + 4] = 3;
            records[at + 5] = (byte)index;
            records[at + 6] = (byte)(1 - index);
        }

        var grid = new byte[12];
        grid[6] = 1;
        var metas = new byte[16];
        metas[8] = 1;
        var elements = new byte[64];
        elements.AsSpan(32, 32).Fill(255);
        var raw = new byte[10];
        raw[0] = 2;
        raw[6] = 100;

        ZodiacNativeData.Block Block(string name, byte[] data)
        {
            return new ZodiacNativeData.Block(name, 0, data.Length, false, data);
        }

        return new ZodiacNativeData.Occlusion(0, 128, 128,
            [
                Block("map", map), Block("objects", records), Block("grids", grid), Block("metas", metas),
                Block("elements", elements)
            ],
            Block("depth", raw),
            [new ZodiacNativeData.DepthProfile(0, 0, 0, 0, [new ZodiacNativeData.DepthStep(100, 0)], raw)]);
    }

    private static int[] Ints(JsonElement row)
    {
        return row.EnumerateArray().Select(value => value.GetInt32()).ToArray();
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
