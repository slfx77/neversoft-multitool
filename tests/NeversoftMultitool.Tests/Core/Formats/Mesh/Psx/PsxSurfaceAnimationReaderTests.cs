using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Hand-made tagged chunks through <see cref="PsxSurfaceAnimationReader" />:
///     the texture-wibble zero-amplitude flags the engine computes at load
///     (M3dInit_FlagZeroWibbles, gated by the build's
///     <see cref="PsxEngineProfile.WibbleSineGate" />) and the integer
///     colour-pulse still.
/// </summary>
public sealed class PsxSurfaceAnimationReaderTests
{
    private const ushort Ps1Version = 0x04;
    private const ushort PortVersion = 0x06;
    private const uint TextureWibbleTag = 6;
    private const uint ColourPulseTag = 7;

    /// <summary>Every corner but one carries amplitude 1, phase 0 on both axes.</summary>
    private const byte LowAmplitude = 0x10;

    /// <summary>
    ///     With a gate, an axis keeps its sine only when some corner of some
    ///     face reaches the gate: 6 in Spider-Man and the early THPS2
    ///     prototypes, 2 in THPS2 final, THPS3 and THPS4. The deciding corner
    ///     is the last corner of the second face; once an axis is on, every
    ///     corner's own amplitude is drawn, so the amplitude-1 corners move
    ///     too. The stored bytes (0, as shipped) do not matter.
    /// </summary>
    [Theory]
    [InlineData(6, 5, 6, true, false)]
    [InlineData(6, 6, 5, false, true)]
    [InlineData(6, 15, 0, false, true)]
    [InlineData(6, 0, 15, true, false)]
    [InlineData(6, 5, 5, true, true)]
    [InlineData(6, 6, 6, false, false)]
    [InlineData(2, 1, 2, true, false)]
    [InlineData(2, 2, 1, false, true)]
    [InlineData(2, 1, 1, true, true)]
    [InlineData(2, 2, 2, false, false)]
    public void Ps1Wibble_GateDecidesEachAxis(int gate, int uAmplitude, int vAmplitude, bool zeroU, bool zeroV)
    {
        var mesh = CreateMesh(2);
        Apply(Ps1Version, TextureWibbleTag, WibbleChunk(0, Amplitudes(uAmplitude, vAmplitude)), mesh);

        foreach (var face in mesh.Faces)
        {
            var wibble = Assert.IsType<PsxTextureWibble>(face.TextureWibble);
            Assert.Equal((byte)Math.Max(uAmplitude, 1), wibble.LargestUAmplitude);
            Assert.Equal((byte)Math.Max(vAmplitude, 1), wibble.LargestVAmplitude);
            Assert.Equal((zeroU, zeroV), wibble.ZeroAmplitudes(gate));
        }

        var lowCorner = Corner(Ps1Version, mesh.Faces[0], 0, gate);
        Assert.Equal((byte)(zeroU ? 0 : 1), lowCorner.UAmplitude);
        Assert.Equal((byte)(zeroV ? 0 : 1), lowCorner.VAmplitude);
        Assert.Equal(16, lowCorner.UVelocity);
        Assert.Equal(-8, lowCorner.VVelocity);

        var decidingCorner = Corner(Ps1Version, mesh.Faces[1], 3, gate);
        Assert.Equal((byte)(zeroU ? 0 : uAmplitude), decidingCorner.UAmplitude);
        Assert.Equal((byte)(zeroV ? 0 : vAmplitude), decidingCorner.VAmplitude);
        Assert.Equal((byte)3, decidingCorner.UPhase);
        Assert.Equal((byte)5, decidingCorner.VPhase);
    }

    /// <summary>
    ///     A build with a gate overwrites both stored bytes, whatever they
    ///     hold. The reader still keeps them as stored.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(255)]
    public void Ps1Wibble_GateOverwritesTheStoredZeroBytes(int stored)
    {
        var mesh = CreateMesh(2);
        Apply(Ps1Version, TextureWibbleTag, WibbleChunk((byte)stored, Amplitudes(6, 5)), mesh);

        var wibble = Assert.IsType<PsxTextureWibble>(mesh.Faces[0].TextureWibble);
        Assert.Equal(stored != 0, wibble.StoredZeroUAmplitudes);
        Assert.Equal(stored != 0, wibble.StoredZeroVAmplitudes);
        Assert.Equal((false, true), wibble.ZeroAmplitudes(6));
    }

    /// <summary>
    ///     Without a gate (an executable with no load-time routine, or none
    ///     found) the stored bytes stand: 0 draws every amplitude, the
    ///     amplitude-1 corners included; a non-zero byte switches its axis off.
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(255, true)]
    public void Ps1Wibble_WithoutAGateKeepsTheStoredBytes(int stored, bool zeroed)
    {
        var mesh = CreateMesh(2);
        Apply(Ps1Version, TextureWibbleTag, WibbleChunk((byte)stored, Amplitudes(1, 1)), mesh);

        var wibble = Assert.IsType<PsxTextureWibble>(mesh.Faces[0].TextureWibble);
        Assert.Equal((zeroed, zeroed), wibble.ZeroAmplitudes(null));
        var corner = Corner(Ps1Version, mesh.Faces[1], 3, null);
        Assert.Equal((byte)(zeroed ? 0 : 1), corner.UAmplitude);
        Assert.Equal((byte)(zeroed ? 0 : 1), corner.VAmplitude);
    }

    /// <summary>
    ///     The largest amplitude counts every raw face of the item, a face the
    ///     geometry reader set aside included: the engine's load-time routine
    ///     walks the item's own face records.
    /// </summary>
    [Fact]
    public void Ps1Wibble_SetAsideFaceCountsTowardTheGate()
    {
        var mesh = CreateMesh(2, setAsideRawFace: 1);
        Apply(Ps1Version, TextureWibbleTag, WibbleChunk(0, Amplitudes(6, 5)), mesh);

        var face = Assert.Single(mesh.Faces);
        var wibble = Assert.IsType<PsxTextureWibble>(face.TextureWibble);
        Assert.Equal((byte)6, wibble.LargestUAmplitude);
        Assert.Equal((byte)5, wibble.LargestVAmplitude);
        Assert.Equal((false, true), wibble.ZeroAmplitudes(6));
        var corner = Corner(Ps1Version, face, 0, 6);
        Assert.Equal((byte)1, corner.UAmplitude);
        Assert.Equal((byte)0, corner.VAmplitude);
    }

    /// <summary>Spider-Man PC's wibble routine has no zero gate: an amplitude below 6 still moves.</summary>
    [Fact]
    public void PortWibble_DrawsEveryNonZeroAmplitude()
    {
        var mesh = CreateMesh(2);
        Apply(PortVersion, TextureWibbleTag, WibbleChunk(0, Amplitudes(5, 1)), mesh);

        var wibble = Assert.IsType<PsxTextureWibble>(mesh.Faces[1].TextureWibble);
        Assert.Equal((false, false), wibble.ZeroAmplitudes(null));
        var corner = Corner(PortVersion, mesh.Faces[1], 3, null);
        Assert.Equal((byte)5, corner.UAmplitude);
        Assert.Equal((byte)1, corner.VAmplitude);
    }

    /// <summary>
    ///     The still is the byte the engine writes: weight 1365 floors the
    ///     falling red to 166 and the one-byte blue fall to 9 (a float lerp gave
    ///     166.67 and 9.67). A pulse serialized on a zero-interval key starts on
    ///     the key after it.
    /// </summary>
    [Fact]
    public void ColourPulseStill_UsesTheEngineIntegerForm()
    {
        byte[] chunk =
        [
            3, 2, 0, 1, 200, 100, 10, 3, 100, 200, 9, 3,
            2, 3, 1, 0, 255, 0, 0, 4, 0, 255, 0, 0, 0, 0, 255, 4
        ];
        var palette = Enumerable.Repeat(new Vector4(0.5f, 0.5f, 0.5f, 1f), 4).ToArray();

        var result = Apply(Ps1Version, ColourPulseTag, chunk, CreateMesh(0), palette);

        Assert.Equal(2, result.ColourPulses.Count);
        Assert.NotNull(result.Palette);
        Assert.Equal(new Vector4(166f / 255f, 133f / 255f, 9f / 255f, 1f), result.Palette[3]);
        Assert.Equal(new Vector4(0f, 0f, 1f, 1f), result.Palette[2]);
        Assert.Equal(new Vector4(0.5f, 0.5f, 0.5f, 1f), result.Palette[1]);
        Assert.Equal(new Vector4(0.5f, 0.5f, 0.5f, 1f), palette[3]);
    }

    private static ModelTextureWibble Corner(ushort version, PsxFace face, int slot, int? sineGate)
    {
        var corner = ModelTextureWibble.FromFace(version, face, slot, (64, 64), sineGate);
        Assert.True(corner.HasValue);
        return corner.GetValueOrDefault();
    }

    /// <summary>Corner amplitude/phase bytes for two faces; only the second face's last corner varies.</summary>
    private static (byte U, byte V)[][] Amplitudes(int uAmplitude, int vAmplitude)
    {
        var deciding = ((byte)((uAmplitude << 4) | 3), (byte)((vAmplitude << 4) | 5));
        return
        [
            [(LowAmplitude, LowAmplitude), (LowAmplitude, LowAmplitude), (LowAmplitude, LowAmplitude), (LowAmplitude, LowAmplitude)],
            [(LowAmplitude, LowAmplitude), (LowAmplitude, LowAmplitude), (LowAmplitude, LowAmplitude), deciding]
        ];
    }

    /// <summary>One tag-6 item record for object 0 followed by the zero offset that ends the table.</summary>
    private static byte[] WibbleChunk(byte storedZero, (byte U, byte V)[][] faces)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(12u); // ItemOffset: object 0 (36-byte records from offset 12)
        writer.Write((short)16); // uVel
        writer.Write((short)-8); // vVel
        writer.Write(595); // Frequency
        writer.Write((ushort)faces.Length);
        writer.Write(storedZero); // ZeroUAmplitudes as stored
        writer.Write(storedZero); // ZeroVAmplitudes as stored
        foreach (var face in faces)
        {
            foreach (var (u, v) in face)
            {
                writer.Write((byte)10);
                writer.Write((byte)20);
                writer.Write(u);
                writer.Write(v);
            }
        }

        writer.Write(0u);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    ///     A mesh of <paramref name="rawFaceCount" /> raw faces, every one
    ///     accepted except <paramref name="setAsideRawFace" /> when given.
    /// </summary>
    private static PsxMesh CreateMesh(int rawFaceCount, int? setAsideRawFace = null)
    {
        var faces = new List<PsxFace>();
        var reads = new List<PsxFaceReadInfo>();
        for (var index = 0; index < rawFaceCount; index++)
        {
            var accepted = index != setAsideRawFace;
            int? acceptedFaceIndex = accepted ? faces.Count : null;
            if (accepted)
            {
                faces.Add(new PsxFace { IsQuad = true, IsTextured = true });
            }

            reads.Add(new PsxFaceReadInfo
            {
                RawFaceIndex = index,
                Offset = 0,
                Flags = 0,
                Length = 0,
                BytesConsumed = 0,
                UnderreadBytes = 0,
                OverreadBytes = 0,
                IsLengthAligned = true,
                IsAccepted = accepted,
                AcceptedFaceIndex = acceptedFaceIndex
            });
        }

        return new PsxMesh { Vertices = [], Normals = [], Faces = faces, FaceReadInfos = reads };
    }

    /// <summary>A minimal file: word 1 points at a chain of one chunk and the stop tag.</summary>
    private static PsxSurfaceAnimationResult Apply(
        ushort version,
        uint tag,
        byte[] chunk,
        PsxMesh mesh,
        Vector4[]? palette = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
        {
            writer.Write((uint)version);
            writer.Write(8u);
            writer.Write(tag);
            writer.Write((uint)chunk.Length);
            writer.Write(chunk);
            writer.Write(uint.MaxValue);
        }

        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        return PsxSurfaceAnimationReader.ApplyStaticFrame(
            reader,
            version,
            [new PsxMeshObject { MeshIndex = 0 }],
            [mesh],
            palette,
            true);
    }
}
