using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
///     Zodiac's source-proven S3D06 model-local pose, before camera projection.
///     Rigid parts use Q30 Rz(-C) Rx(-A) Ry(-B), followed by their translation;
///     every part subtracts the frame's signed XYZ anchor. The fourth frame byte is opaque.
///     This is gated to the six original payloads; ordinary GBA exports keep their own policy.
/// </summary>
public sealed class ZodiacModelPose
{
    public const string ArmImageSha256 = "d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7";
    public const string QuarterWaveSha256 = "160e4a1fb7ffa203484018ea86b99c7dabba564e5a34bc253f44572a53eb302c";
    public const long One = 1L << 30;

    private static readonly string[] PayloadHashes =
    [
        "cb6f692b6515643585f983ff3ae8f178a42b8a5eb1963c6ced31e0f1589cf82b",
        "f2e6ac1bec46b12eecb96bcfd18498a35b44d15f64e7a86d8fa7e8b034596cf9",
        "955456f5b810dcc23d15fd1bca736e3ce5ae8bc6917cec096026cae94ffb3f86",
        "9f03629c9c530ac744eab97b05dca8d4da0bf424500d7625b64ce40b792ba9a3",
        "b4be25855b205aacc5dfa11a17690dfde2ba9efd90df49338edbc3c9fb599f9f",
        "edad0a3ff81f475b21557be8c245cbffb2c607251dffa14238e98da86a55e3e0"
    ];

    private static readonly int[] QuarterWave = BuildQuarterWave();
    private readonly int? alternatePart;
    private readonly GbaThps4RiderModel.ModelInfo model;

    private ZodiacModelPose(GbaThps4RiderModel.ModelInfo model, string payloadSha256, int? alternatePart = null)
    {
        this.model = model;
        PayloadSha256 = payloadSha256;
        this.alternatePart = alternatePart;
    }

    public string PayloadSha256 { get; }
    public int FrameCount => model.FrameCount;
    public int VertexCount => model.VertexCount;

    /// <summary>Only the audited rider's native alternate part2 uses the extra vertex block.</summary>
    internal ZodiacModelPose WithAlternatePart(int? part)
    {
        if (part != null && (part != 2 || model.Index != 0))
        {
            throw new ArgumentOutOfRangeException(nameof(part));
        }

        return new ZodiacModelPose(model, PayloadSha256, part);
    }

    /// <summary>Snapshots and independently validates the payload; unknown revisions return null.</summary>
    public static ZodiacModelPose? TryCreate(byte[] payload, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        token.ThrowIfCancellationRequested();
        if (payload.Length is < GbaThps4RiderModel.HeaderSize or > 2 * 1024 * 1024)
        {
            return null;
        }

        var copy = payload.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(copy));
        var index = Array.IndexOf(PayloadHashes, hash);
        if (index < 0)
        {
            return null;
        }

        var parsed = GbaThps4RiderModel.TryParsePayload(copy, index)
                     ?? throw new InvalidDataException("Known Zodiac model failed its S3D structural validation");
        return new ZodiacModelPose(parsed, hash);
    }

    public Anchor ReadAnchor(int frame)
    {
        var offset = FrameOffset(frame);
        return new Anchor(unchecked((sbyte)model.Data[offset]), unchecked((sbyte)model.Data[offset + 1]),
            unchecked((sbyte)model.Data[offset + 2]), model.Data[offset + 3]);
    }

    /// <summary>Exact model-local Q30 coordinates; preserves the source matrix's integer products.</summary>
    public PointQ30[] ReadFrameQ30(int frame, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var frameOffset = FrameOffset(frame);
        var anchor = ReadAnchor(frame);
        var output = new PointQ30[model.VertexCount];
        var cursor = 0;
        foreach (var part in model.Parts)
        {
            token.ThrowIfCancellationRequested();
            if (part.VertexCount == 0)
            {
                continue;
            }

            var vertices = alternatePart == part.Index ? 0xD60
                : part.IsStatic ? part.StaticOffset : frameOffset + part.FrameOffset;
            // Native transforms the original 24 slots even for the alternate 20-vertex
            // block. Its last four slots overlap the first frame header/body bytes.
            // No alternate face references them, and no extra geometry is invented.
            var dx = -anchor.X;
            var dy = -anchor.Y;
            var dz = -anchor.Z;
            int[]? matrix = null;
            if (part.IsStatic)
            {
                var record = frameOffset + part.FrameOffset;
                dx += unchecked((sbyte)model.Data[record]);
                dy += unchecked((sbyte)model.Data[record + 1]);
                dz += unchecked((sbyte)model.Data[record + 2]);
                matrix = RotationMatrixQ30(BinaryPrimitives.ReadUInt32LittleEndian(model.Data.AsSpan(record + 4)));
            }

            for (var vertex = 0; vertex < part.VertexCount; vertex++)
            {
                var offset = vertices + vertex * 3;
                var x = unchecked((sbyte)model.Data[offset]);
                var y = unchecked((sbyte)model.Data[offset + 1]);
                var z = unchecked((sbyte)model.Data[offset + 2]);
                output[cursor++] = matrix == null
                    ? new PointQ30((x + dx) * One, (y + dy) * One, (z + dz) * One)
                    : new PointQ30(matrix[0] * (long)x + matrix[1] * (long)y + matrix[2] * (long)z + dx * One,
                        matrix[3] * (long)x + matrix[4] * (long)y + matrix[5] * (long)z + dy * One,
                        matrix[6] * (long)x + matrix[7] * (long)y + matrix[8] * (long)z + dz * One);
            }
        }

        return output;
    }

    /// <summary>Unprojected source model axes and units; no viewport or rasterizer rounding.</summary>
    public Vector3[] ReadFrame(int frame, CancellationToken token = default)
    {
        return ReadFrameQ30(frame, token).Select(static p => new Vector3((float)(p.X / (double)One),
            (float)(p.Y / (double)One), (float)(p.Z / (double)One))).ToArray();
    }

    /// <summary>The existing rider GLB convention: scale 2, (x,z,-y), preserving chirality.</summary>
    internal Vector3[] ReadGlbFrame(int frame, CancellationToken token = default)
    {
        return ReadFrameQ30(frame, token).Select(static p => new Vector3((float)(2 * p.X / (double)One),
            (float)(2 * p.Z / (double)One), (float)(-2 * p.Y / (double)One))).ToArray();
    }

    internal static int[] RotationMatrixQ30(uint packed)
    {
        if ((packed & 0xC0000000) != 0)
        {
            throw new InvalidDataException("Zodiac rotation has reserved upper bits set");
        }

        static int Signed10(uint value)
        {
            return ((int)(value & 1023) ^ 512) - 512;
        }

        var a = Signed10(packed) * 4;
        var b = Signed10(packed >> 10) * 4;
        var c = Signed10(packed >> 20) * 4;
        int[] result = [(int)One, 0, 0, 0, (int)One, 0, 0, 0, (int)One];
        RotateRows(result, 0, 2, b, false);
        RotateRows(result, 1, 2, a, true);
        RotateRows(result, 0, 1, c, true);
        return result;
    }

    private static void RotateRows(int[] matrix, int first, int second, int angle, bool positive)
    {
        var (sin, cos) = SinCos(angle);
        if (!positive)
        {
            sin = -sin;
        }

        for (var column = 0; column < 3; column++)
        {
            var x = matrix[first * 3 + column];
            var y = matrix[second * 3 + column];
            matrix[first * 3 + column] = (int)((x * (long)cos + y * (long)sin) >> 30);
            matrix[second * 3 + column] = (int)((-x * (long)sin + y * (long)cos) >> 30);
        }
    }

    private static (int Sin, int Cos) SinCos(int angle)
    {
        var offset = angle & 1023;
        var sin = QuarterWave[offset];
        var cos = QuarterWave[1024 - offset];
        return ((angle >> 10) & 3) switch
        {
            0 => (sin, cos), 1 => (cos, -sin), 2 => (-sin, -cos), _ => (-cos, sin)
        };
    }

    private static int[] BuildQuarterWave()
    {
        var table = new int[1025];
        var bytes = new byte[table.Length * sizeof(int)];
        for (var i = 0; i < table.Length; i++)
        {
            table[i] = (int)Math.Floor(Math.Sin(i * Math.PI / 2048) * One);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * sizeof(int)), table[i]);
        }

        // This formula matches every stored value in the audited ARM revision.
        // Verify runtime math portability before applying any source rotation.
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != QuarterWaveSha256)
        {
            throw new InvalidDataException("This platform did not reproduce the Zodiac Q30 sine table");
        }

        return table;
    }

    private int FrameOffset(int frame)
    {
        if ((uint)frame >= (uint)model.FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        return model.PoseOffset + frame * model.FrameStride;
    }

    public readonly record struct Anchor(sbyte X, sbyte Y, sbyte Z, byte OpaqueFourthByte);

    public readonly record struct PointQ30(long X, long Y, long Z);
}
