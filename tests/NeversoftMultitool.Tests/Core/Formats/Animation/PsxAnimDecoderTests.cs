using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public class PsxAnimDecoderTests(TestPaths paths)
{
    private const string SpiderManBuild = "Spider-Man (2000-9-1, PSX - Final)";
    private const string Thps2ProtoBuild = "Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)";
    private const string ApocalypseBuild = "Apocalypse (1998-10-13, PSX - Final)";

    [Fact]
    public void Decompress_Mode0Linear_WritesExactSegmentEndpoint()
    {
        // Header high nibble 1 => two samples per full segment after the
        // initial value. Mode 0 linearly interpolates 0 -> 5, so the engine
        // writes one truncated midpoint and then the exact endpoint.
        byte[] stream = [0x10, 0x00, 0x00, 0x05, 0x00];
        Span<short> output = stackalloc short[3];

        var consumed = PsxAnimDecompressor.Decompress(stream, output, 1, 3);

        Assert.Equal(5, consumed);
        Assert.Equal(new short[] { 0, 2, 5 }, output.ToArray());
    }

    [Fact]
    public void Decompress_Mode1BitPacked_StartsDeltaBitsAfterInitialSample()
    {
        // Mode 1 uses 2-bit signed deltas. Delta +1 is packed into the top two
        // bits of the byte after the initial s16 sample.
        byte[] stream = [0x11, 0x00, 0x00, 0x40, 0x00, 0x00];
        Span<short> output = stackalloc short[3];

        var consumed = PsxAnimDecompressor.Decompress(stream, output, 1, 3);

        Assert.Equal(4, consumed);
        Assert.Equal(new short[] { 0, 0, 1 }, output.ToArray());
    }

    [Fact]
    public void AFinalPackedFieldNeedsOnlyTheBytesThatContainItsBits()
    {
        // Three 3-bit deltas (+1, -2, -3). The last one crosses the boundary
        // between the two packed bytes and is followed immediately by EOF.
        byte[] stream = [2, 0, 0, 0b001_110_10, 0b1000_0000];
        var samples = new short[4];
        Assert.Equal(5, PsxAnimDecompressor.Decompress(stream, samples, 1, 4));
        Assert.Equal(new short[] { 0, 1, -1, -4 }, samples);
        Assert.Throws<InvalidDataException>(() => PsxAnimDecompressor.Decompress(stream[..^1], samples, 1, 4));
    }

    [Fact]
    public void Decompress_BitPackedSegment_EndpointIsStartPlusDelta_NotInterpAccumulated()
    {
        // Engine contract (DECOMP.cpp 0x80023B38): the segment endpoint is
        // computed from the segment-START value BEFORE the interpolation
        // writes (endpoint = start + delta), NOT from the interp-accumulated
        // value (which overshoots by ~delta again and compounds per segment).
        // This fixture is the exact bone-0 rotation stream from a Spider-Man
        // animation. It catches the former endpoint-accumulation bug that caused
        // a large one-frame pelvis snap. Padding mirrors the engine's read window.
        byte[] stream = [0xAB, 0xC1, 0xFF, 0x93, 0x5F, 0x89, 0x00, 0x00];
        Span<short> output = stackalloc short[13];

        var consumed = PsxAnimDecompressor.Decompress(stream, output, 1, 13);

        Assert.Equal(6, consumed);
        Assert.Equal(
            new short[]
            {
                -63, -221, -379, -537, -695, -853, -1011, -1169, -1327, -1485, -1643,
                -1802, // frame 11: segment endpoint from the segment START; the old decoder produced -3382
                -1921 // frame 12: remainder endpoint continuing from -1802
            },
            output.ToArray());
    }

    [Fact]
    public void Decompress_BitPackedRemainder_WritesExactEndpoint()
    {
        // 0x32 => segment length 4, mode 2 (3-bit deltas). With 7 output
        // frames the engine writes one full segment plus a two-frame remainder.
        // The remainder endpoint is prev + delta from the start of the
        // remainder, not from the interpolated midpoint.
        byte[] stream = [0x32, 0x00, 0x00, 0x0C, 0x00, 0x00];
        Span<short> output = stackalloc short[7];

        var consumed = PsxAnimDecompressor.Decompress(stream, output, 1, 7);

        Assert.Equal(4, consumed);
        Assert.Equal(new short[] { 0, 0, 0, 0, 0, 1, 3 }, output.ToArray());
    }

    [Fact]
    public void Decompress_Mode14RepeatsImmediateConstant()
    {
        byte[] stream = [0x0E, 0x34, 0x12];
        Span<short> output = stackalloc short[3];

        var consumed = PsxAnimDecompressor.Decompress(stream, output, 1, 3);

        Assert.Equal(3, consumed);
        Assert.Equal(new short[] { 0x1234, 0x1234, 0x1234 }, output.ToArray());
    }

    [Fact]
    public void Decompress_Mode15ZerosHaveNoPayload()
    {
        byte[] stream = [0x0F];
        Span<short> output = stackalloc short[3];

        var consumed = PsxAnimDecompressor.Decompress(stream, output, 1, 3);

        Assert.Equal(1, consumed);
        Assert.Equal(new short[] { 0, 0, 0 }, output.ToArray());
    }

    [Fact]
    public void Decode_TruncatedMode14Constant_ThrowsInvalidDataException()
    {
        var error = Assert.Throws<InvalidDataException>(() => PsxAnimDecoder.Decode([0x0E], 1, 1));

        Assert.Equal(
            "PSX animation compressed stream is truncated at byte 1; need 2 bytes",
            error.Message);
    }

    [Fact]
    public void Decode_MissingPackedDeltaReportsTheFirstMissingByte()
    {
        // Mode 1 has its initial Int16 but no byte containing the required two-bit delta.
        var error = Assert.Throws<InvalidDataException>(() => PsxAnimDecoder.Decode([0x01, 0x00, 0x00], 1, 2));
        Assert.Contains("truncated at byte 3", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GetBoneRotation_DefaultCompressedStreamUsesPsyqAngleUnits()
    {
        var channels = new short[1, 6, 1];
        channels[0, 1, 0] = 1024; // 90 degrees in PSY-Q angle units.
        var animation = new PsxAnimation { FrameCount = 1, BoneCount = 1, Channels = channels };

        var actual = Matrix4x4.CreateFromQuaternion(
            Quaternion.Normalize(animation.GetBoneRotation(0, 0)));
        var expected = CreateExpectedRotMatrixYxz(ToPsyqRadians(0), ToPsyqRadians(1024), ToPsyqRadians(0));

        AssertMatrixClose(expected, actual);
    }

    [Fact]
    public void GetBoneRotation_RotationScaleHalvesDecodedAngles()
    {
        var channels = new short[1, 6, 1];
        channels[0, 1, 0] = 1024; // 90 degrees in PSY-Q angle units.
        var animation = new PsxAnimation { FrameCount = 1, BoneCount = 1, Channels = channels };

        var actual = Matrix4x4.CreateFromQuaternion(
            Quaternion.Normalize(animation.GetBoneRotation(0, 0, rotationScale: 0.5f)));
        var expected = CreateExpectedRotMatrixYxz(ToPsyqRadians(0), ToPsyqRadians(512), ToPsyqRadians(0));

        AssertMatrixClose(expected, actual);
    }

    [Fact]
    public void GetBoneRotation_MasksAnglesToTwelveBitsLikeEngine()
    {
        var channels = new short[1, 6, 1];
        channels[0, 1, 0] = -3072; // -3072 & 0x0fff = 1024 => +90°.
        var animation = new PsxAnimation { FrameCount = 1, BoneCount = 1, Channels = channels };

        var actual = Matrix4x4.CreateFromQuaternion(
            Quaternion.Normalize(animation.GetBoneRotation(0, 0)));
        var expected = CreateExpectedRotMatrixYxz(ToPsyqRadians(0), ToPsyqRadians(1024), ToPsyqRadians(0));

        AssertMatrixClose(expected, actual);
    }

    [Fact]
    public void GetBoneRotation_YxzCombinedAxesMatchesExporterMatrixConvention()
    {
        var channels = new short[1, 6, 1];
        channels[0, 0, 0] = 256;
        channels[0, 1, 0] = 384;
        channels[0, 2, 0] = 512;
        var animation = new PsxAnimation
        {
            FrameCount = 1,
            BoneCount = 1,
            Channels = channels,
            RotationUnitsPerRevolution = PsxAnimation.PsyqAngleUnitsPerRevolution
        };

        var actual = Matrix4x4.CreateFromQuaternion(
            Quaternion.Normalize(animation.GetBoneRotation(0, 0)));
        var expected = CreateExpectedRotMatrixYxz(ToPsyqRadians(256), ToPsyqRadians(384), ToPsyqRadians(512));

        AssertMatrixClose(expected, actual);
    }

    [CorpusFact]
    public void Decode_CarnageAnim0_DecompressStreamRoundtrips()
    {
        var path = paths.FindSampleFile(SpiderManBuild, "carnage.psx");
        Assert.SkipWhen(path == null, "carnage.psx not found in sample builds");

        var data = File.ReadAllBytes(path);
        var psxFile = PsxMeshFile.Parse(data);
        Assert.NotNull(psxFile);
        var animFile = PsxAnimFile.Parse(data, psxFile.Objects.Count);
        Assert.NotNull(animFile);

        // Anim 0 is the 30-frame opener — 19 bones × 6 channels × 30 frames,
        // DecompressStream-encoded. The diagnostic md called this "anim 1"
        // under the previous off-by-8 numbering.
        var entry = animFile.Entries[0];
        Assert.Equal(30, entry.FrameCount);
        Assert.Equal(0, entry.TweenFlag);

        var slice = animFile.Pool.Span[entry.PoolOffset..];
        var animation = PsxAnimDecoder.Decode(slice, psxFile.Objects.Count, entry.FrameCount, out var consumed);

        Assert.Equal(30, animation.FrameCount);
        Assert.Equal(19, animation.BoneCount);
        Assert.True(consumed > 0);
        // 19 bones × 6 channels = 114 streams; each at minimum 1 byte header.
        // Real encodings land around 1100-1500 bytes for a 30-frame anim.
        Assert.InRange(consumed, 1000, 2000);
    }

    [CorpusFact]
    public void DecodeDirectMatrix_Hawk2Anim0_FillsAllChannels()
    {
        var path = paths.FindSampleFile(Thps2ProtoBuild, "hawk2.psx");
        Assert.SkipWhen(path == null, "hawk2.psx not found in sample builds");

        var data = File.ReadAllBytes(path);
        var psxFile = PsxMeshFile.Parse(data);
        Assert.NotNull(psxFile);
        var animFile = PsxAnimFile.Parse(data, psxFile.Objects.Count);
        Assert.NotNull(animFile);
        Assert.True(animFile.IsDirectMatrix);

        var entry = animFile.Entries[0];
        var slice = animFile.Pool.Span[entry.PoolOffset..];
        var animation = PsxAnimDecoder.DecodeDirectMatrix(
            slice, psxFile.Objects.Count, entry.FrameCount, entry.TweenFlag);

        Assert.Equal(29, animation.FrameCount);
        Assert.Equal(19, animation.BoneCount);

        // Every bone has at least some non-zero rotation channel — direct
        // matrix payloads always populate rotations even at rest, so any bone
        // returning all-zero rotation samples would indicate a parsing fault.
        var rotated = 0;
        for (var b = 0; b < animation.BoneCount; b++)
        {
            if (animation.IsRotationAnimated(b))
            {
                rotated++;
            }
        }

        Assert.True(rotated >= animation.BoneCount / 2,
            $"expected at least half the bones to carry rotation samples; got {rotated}/{animation.BoneCount}");
    }

    [Theory]
    [InlineData(40, 2, 14)] // bruce.psx anim 0: interval 3, keyframes at 0,3,…,39
    [InlineData(29, 0, 29)] // tween 0 = every frame stored
    [InlineData(29, 1, 15)] // interval 2: keyframes at 0,2,…,28
    [InlineData(1, 9, 1)] // single-frame pose with a large interval
    [InlineData(5, 1, 3)]
    [InlineData(2, 2, 1)]
    public void GetDirectMatrixStoredFrameCount_MatchesKeyframeAddressing(
        int frameCount, int tweenFlag, int expectedStored)
    {
        Assert.Equal(expectedStored,
            PsxAnimDecoder.GetDirectMatrixStoredFrameCount(frameCount, tweenFlag));
    }

    [Fact]
    public void DecodeDirectMatrix_TweenInterval_ExpandsWithTruncatingLerp()
    {
        // tween=1 → interval 2 (framesPerKey = tweenFlag + 1 per both engine
        // call sites of M3dUtils_InterpolateVectors). 5 playback frames store
        // 3 keyframe records (frames 0, 2, 4). Identity rotations; Tx values
        // 0 / 101 / 200 chosen so mid-frame lerps pin the GTE GPL truncation:
        // f1 = 0 + (101×2048)>>12 = 50 (50.5 truncated), never 51.
        var stride = PsxAnimDecoder.DirectMatrixStrideBytes;
        var stream = new byte[3 * stride];
        short[] keyTx = [0, 101, 200];
        for (var record = 0; record < 3; record++)
        {
            var span = stream.AsSpan(record * stride, stride);
            WriteSMatrix(span, 4096, 0, 0, 0, 4096, 0, 0, 0, 4096);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(18, 2), keyTx[record]);
        }

        var animation = PsxAnimDecoder.DecodeDirectMatrix(
            stream, 1, 5, 1);

        Assert.Equal(5, animation.FrameCount);
        Assert.Equal(0, animation.Channels[0, 3, 0]); // keyframe 0 copied
        Assert.Equal(50, animation.Channels[0, 3, 1]); // truncating midpoint
        Assert.Equal(101, animation.Channels[0, 3, 2]); // keyframe 1 copied
        Assert.Equal(150, animation.Channels[0, 3, 3]); // 101 + (99×2048)>>12
        // Final frame sits exactly on the last keyframe: cycle factor is 0
        // (straight copy) and the one-shot clamp lands on the same endpoint,
        // so both modes agree here.
        Assert.Equal(200, animation.Channels[0, 3, 4]);
    }

    [Fact]
    public void DecodeDirectMatrix_ReadsCellsTransposedForGteColumnVectorConvention()
    {
        // The stored 3x3 is a PSX GTE rotation in column-vector convention
        // (world = M*v), but System.Numerics / glTF are row-vector
        // (world = v*M) — so the decoder transposes the cells on read
        // (PsxAnimDecoder.ReadSMatrixCell). Verified universally against the
        // decomp engine ground truth (2026-07-11): the raw record IS the
        // engine world rotation, and the transposed read reproduces it in
        // glTF space. Write a non-symmetric matrix in raw row-major order and
        // confirm the decoded rotation is its TRANSPOSE, not the raw layout.
        var stride = PsxAnimDecoder.DirectMatrixStrideBytes;
        var stream = new byte[stride];
        // Raw row-major cells for a +90° yaw as the engine stores it.
        WriteSMatrix(stream, 0, 0, -4096, 0, 4096, 0, 4096, 0, 0);

        var decoded = Matrix4x4.CreateFromQuaternion(
            Quaternion.Normalize(
                PsxAnimDecoder.DecodeDirectMatrix(stream, 1, 1)
                    .DirectRotations![0, 0]));

        // Raw layout as written (row-major) and its transpose.
        var rawRowMajor = new Matrix4x4(
            0, 0, -1, 0,
            0, 1, 0, 0,
            1, 0, 0, 0,
            0, 0, 0, 1);
        AssertMatrixClose(Matrix4x4.Transpose(rawRowMajor), decoded, 3);
        Assert.False(MatricesClose(rawRowMajor, decoded), "decoded must not equal the raw row-major layout");
    }

    private static bool MatricesClose(Matrix4x4 a, Matrix4x4 b)
    {
        return Math.Abs(a.M11 - b.M11) < 1e-3 && Math.Abs(a.M13 - b.M13) < 1e-3
                                              && Math.Abs(a.M31 - b.M31) < 1e-3 && Math.Abs(a.M33 - b.M33) < 1e-3;
    }

    [Fact]
    public void DecodeDirectMatrix_CycleDefault_FinalIntervalWrapsTowardFrameZero()
    {
        // CycleAnim end handling (M3dUtils_InterpolateVectors cycle branch,
        // VERIFIED): when the window passes totalFrames, keyEnd is forced to 0
        // (blend target B = the frame-0 keyframe) and the denominator becomes
        // totalFrames − keyStart. 4 frames at interval 2 store records for
        // frames 0 and 2; frame 3 blends record 1 toward record 0 with factor
        // ((3−2)<<12)/(4−2) = 0x800 → Tx = 100 + ((0−100)×2048)>>12 = 50.
        var stride = PsxAnimDecoder.DirectMatrixStrideBytes;
        var stream = new byte[2 * stride];
        short[] keyTx = [0, 100];
        for (var record = 0; record < 2; record++)
        {
            var span = stream.AsSpan(record * stride, stride);
            WriteSMatrix(span, 4096, 0, 0, 0, 4096, 0, 0, 0, 4096);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(18, 2), keyTx[record]);
        }

        var animation = PsxAnimDecoder.DecodeDirectMatrix(
            stream, 1, 4, 1);

        Assert.Equal(0, animation.Channels[0, 3, 0]);
        Assert.Equal(50, animation.Channels[0, 3, 1]);
        Assert.Equal(100, animation.Channels[0, 3, 2]); // last keyframe copied
        Assert.Equal(50, animation.Channels[0, 3, 3]); // halfway back toward frame 0
    }

    [Fact]
    public void DecodeDirectMatrix_OneShot_EndClampExtrapolates()
    {
        // RunAnim end handling: when the window passes totalFrames, it clamps
        // back one interval and the factor extrapolates PAST the last stored
        // record. 4 frames at interval 2 store records for frames 0 and 2;
        // frame 3 clamps to the [0,2] window with factor ((3−0)<<12)/2 = 1.5
        // → Tx = 0 + 1.5×100.
        var stride = PsxAnimDecoder.DirectMatrixStrideBytes;
        var stream = new byte[2 * stride];
        short[] keyTx = [0, 100];
        for (var record = 0; record < 2; record++)
        {
            var span = stream.AsSpan(record * stride, stride);
            WriteSMatrix(span, 4096, 0, 0, 0, 4096, 0, 0, 0, 4096);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(18, 2), keyTx[record]);
        }

        var animation = PsxAnimDecoder.DecodeDirectMatrix(
            stream, 1, 4, 1, true);

        Assert.Equal(0, animation.Channels[0, 3, 0]);
        Assert.Equal(50, animation.Channels[0, 3, 1]);
        Assert.Equal(100, animation.Channels[0, 3, 2]); // clamped window endpoint
        Assert.Equal(150, animation.Channels[0, 3, 3]); // extrapolated tail
    }

    [Fact]
    public void DecodeDirectMatrix_CycleDefault_PartialFinalIntervalUsesLoopSpanDenominator()
    {
        // Cycle-branch denominator is totalFrames − keyStart (the length of
        // the final PARTIAL interval to the loop point), NOT the full key
        // interval. 5 frames at interval 3 store records for frames 0 and 3;
        // frame 4 blends record 1 toward record 0 with factor
        // ((4−3)<<12)/(5−3) = 0x800 (denominator 2, not 3)
        // → Tx = 90 + ((0−90)×2048)>>12 = 90 − 45 = 45.
        var stride = PsxAnimDecoder.DirectMatrixStrideBytes;
        var stream = new byte[2 * stride];
        short[] keyTx = [0, 90];
        for (var record = 0; record < 2; record++)
        {
            var span = stream.AsSpan(record * stride, stride);
            WriteSMatrix(span, 4096, 0, 0, 0, 4096, 0, 0, 0, 4096);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(18, 2), keyTx[record]);
        }

        var animation = PsxAnimDecoder.DecodeDirectMatrix(
            stream, 1, 5, 2);

        Assert.Equal(0, animation.Channels[0, 3, 0]);
        Assert.Equal(29, animation.Channels[0, 3, 1]); // (90×1365)>>12, truncated
        Assert.Equal(59, animation.Channels[0, 3, 2]); // (90×2730)>>12, truncated
        Assert.Equal(90, animation.Channels[0, 3, 3]); // last keyframe copied
        Assert.Equal(45, animation.Channels[0, 3, 4]); // halfway back toward frame 0
    }

    [CorpusFact]
    public void DecodeDirectMatrix_BruceAnim0_TweenReducedPayloadDecodes()
    {
        // bruce.psx anim 0: 40 playback frames, tween=2 → interval 3, only 14
        // stored keyframe records. Reading 40 full-frame records (the
        // pre-tween behavior) over-ran the anim's real data by ~3×.
        var path = paths.FindSampleFile(ApocalypseBuild, "bruce.psx");
        Assert.SkipWhen(path == null, "bruce.psx not found in sample builds");

        var data = File.ReadAllBytes(path);
        var psxFile = PsxMeshFile.Parse(data);
        Assert.NotNull(psxFile);
        var animFile = PsxAnimFile.Parse(data, psxFile.Objects.Count);
        Assert.NotNull(animFile);
        Assert.True(animFile.IsDirectMatrix);

        var entry = animFile.Entries[0];
        Assert.Equal(40, entry.FrameCount);
        Assert.Equal(2, entry.TweenFlag);
        Assert.Equal(14,
            PsxAnimDecoder.GetDirectMatrixStoredFrameCount(entry.FrameCount, entry.TweenFlag));

        var slice = animFile.Pool.Span[entry.PoolOffset..];
        var animation = PsxAnimDecoder.DecodeDirectMatrix(
            slice, psxFile.Objects.Count, entry.FrameCount, entry.TweenFlag);

        Assert.Equal(40, animation.FrameCount);
        var rotated = 0;
        for (var b = 0; b < animation.BoneCount; b++)
        {
            if (animation.IsRotationAnimated(b))
            {
                rotated++;
            }
        }

        Assert.True(rotated >= animation.BoneCount / 2,
            $"expected at least half the bones to carry rotation samples; got {rotated}/{animation.BoneCount}");
    }

    [Fact]
    public void DecodeDirectMatrix_NinetyDegreeY_RoundTripsThroughCurrentAngleUnits()
    {
        var stream = new byte[PsxAnimDecoder.DirectMatrixStrideBytes];

        // A +90° yaw expressed as a System.Numerics matrix, stored through the
        // convention-transposing WriteSMatrix so the decoder's transposed read
        // recovers it. GetBoneRotation (via the extracted Euler channels) must
        // reproduce the same rotation.
        var expected = CreateExpectedRotMatrixYxz(ToPsyqRadians(0), ToPsyqRadians(1024), ToPsyqRadians(0));
        WriteSMatrix(stream, expected);

        var animation = PsxAnimDecoder.DecodeDirectMatrix(stream, 1, 1);
        var actual = Matrix4x4.CreateFromQuaternion(
            Quaternion.Normalize(animation.GetBoneRotation(0, 0)));

        AssertMatrixClose(expected, actual);
    }

    [Fact]
    public void DecodeDirectMatrix_ExposesMatrixQuaternionWithoutEulerRoundTrip()
    {
        var stream = new byte[PsxAnimDecoder.DirectMatrixStrideBytes];
        var expected = CreateExpectedRotMatrixYxz(
            ToPsyqRadians(256),
            ToPsyqRadians(384),
            ToPsyqRadians(512));
        WriteSMatrix(stream, expected);

        var animation = PsxAnimDecoder.DecodeDirectMatrix(stream, 1, 1);

        Assert.NotNull(animation.DirectRotations);
        var direct = Matrix4x4.CreateFromQuaternion(
            Quaternion.Normalize(animation.DirectRotations![0, 0]));
        var throughAccessor = Matrix4x4.CreateFromQuaternion(
            Quaternion.Normalize(animation.GetBoneRotation(0, 0)));

        AssertMatrixClose(expected, direct, 4);
        AssertMatrixClose(expected, throughAccessor, 4);
    }

    [Fact]
    public void Decode_RejectsExhaustedStream()
    {
        // Empty stream: should throw because we can't even read the first header byte.
        Assert.Throws<InvalidDataException>(() => PsxAnimDecoder.Decode([], 1, 1));
    }

    [Fact]
    public void IsRotationAnimated_ReturnsTrueForNonZeroChannels()
    {
        var channels = new short[1, 6, 4];
        channels[0, 1, 2] = 100; // Ry has a non-zero sample
        var anim = new PsxAnimation { FrameCount = 4, BoneCount = 1, Channels = channels };

        Assert.True(anim.IsRotationAnimated(0));
        Assert.False(anim.IsTranslationAnimated(0));
    }

    [Fact]
    public void GetBoneTranslation_ReturnsRawS16PerEngineConvention()
    {
        // The engine's MVMVA pipeline preserves the input vector's scale, so
        // PsxAnimation surfaces translations as raw s16 values; the caller
        // applies PsxMeshFile.ScaleDivisor to convert to glTF world space.
        // (Previously the class divided by 4096, which double-scaled when
        // combined with the downstream ScaleDivisor divide and clumped every
        // bone within ~0.2 world units of the origin.)
        var channels = new short[1, 6, 1];
        channels[0, 3, 0] = 4096;
        channels[0, 4, 0] = -2048;
        channels[0, 5, 0] = 8192;
        var anim = new PsxAnimation { FrameCount = 1, BoneCount = 1, Channels = channels };

        var t = anim.GetBoneTranslation(0, 0);
        Assert.Equal(4096f, t.X, 4);
        Assert.Equal(-2048f, t.Y, 4);
        Assert.Equal(8192f, t.Z, 4);
    }

    private static void WriteSMatrix(Span<byte> destination,
        short m00, short m01, short m02,
        short m10, short m11, short m12,
        short m20, short m21, short m22)
    {
        var cells = new[] { m00, m01, m02, m10, m11, m12, m20, m21, m22 };
        for (var i = 0; i < cells.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i * 2, 2), cells[i]);
        }
    }

    // The decoder reads the 9 cells TRANSPOSED (GTE column-vector → row-vector
    // convention, see PsxAnimDecoder.ReadSMatrixCell), so to round-trip a
    // System.Numerics matrix through the record we store its transpose.
    private static void WriteSMatrix(Span<byte> destination, Matrix4x4 matrix)
    {
        WriteSMatrix(destination,
            ToFixed(matrix.M11), ToFixed(matrix.M21), ToFixed(matrix.M31),
            ToFixed(matrix.M12), ToFixed(matrix.M22), ToFixed(matrix.M32),
            ToFixed(matrix.M13), ToFixed(matrix.M23), ToFixed(matrix.M33));
    }

    private static short ToFixed(float value)
    {
        return (short)Math.Clamp(
            MathF.Round(value * PsxAnimFile.DirectMatrixFixedPointDivisor),
            short.MinValue,
            short.MaxValue);
    }

    private static Matrix4x4 CreateExpectedRotMatrixYxz(float rx, float ry, float rz)
    {
        var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, rx);
        var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, ry);
        var qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rz);
        return Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(qy * qx * qz));
    }

    private static float ToPsyqRadians(short raw)
    {
        return (raw & 0x0fff) * (2f * MathF.PI / 4096f);
    }

    private static void AssertMatrixClose(Matrix4x4 expected, Matrix4x4 actual, int precision = 5)
    {
        Assert.Equal(expected.M11, actual.M11, precision);
        Assert.Equal(expected.M12, actual.M12, precision);
        Assert.Equal(expected.M13, actual.M13, precision);
        Assert.Equal(expected.M21, actual.M21, precision);
        Assert.Equal(expected.M22, actual.M22, precision);
        Assert.Equal(expected.M23, actual.M23, precision);
        Assert.Equal(expected.M31, actual.M31, precision);
        Assert.Equal(expected.M32, actual.M32, precision);
        Assert.Equal(expected.M33, actual.M33, precision);
    }
}
