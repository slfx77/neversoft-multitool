using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Five bounded, fixed corpus fixtures: no directory census or decoder process.
///     PCM hashes were independently produced by official vgmstream r2117, source
///     commit 71e2361042531fe767fb98300cf8c1ee95e539a0, executable SHA-256
///     29DF08C557ADA8269C92A6ABFE3886AD2F65849B0B26BA78A0819B363BBC5B85.
///     Each source was copied alone to input.dsp and decoded with -i (ignore loops).
///     Exception: the all-zero new-record fixture was decoded unchanged through
///     r2117's generic raw DSP TXTH sidecar; its standard DSP recognizer refuses
///     this zero-coefficient input. The four nonsilent fixtures use that recognizer.
///     These pins prove stored mono PCM decoding, not native game mixer/loop fidelity.
/// </summary>
public sealed class WiiDspRealFixtureTests(TestPaths paths)
{
    private const string DownhillJamBuild = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";
    private const string ProvingGroundBuild = "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)";
    private const int SampleRate = 22_050;

    [Fact]
    public void DownhillJam_Fallwater_DecodesAndExportsTheIndependentPcm()
    {
        var source = LooseSource(DownhillJamBuild,
            "streams/streamsn/streams/fx/fallwater", 24_480);
        Verify(source, 42_672, false,
            "8AD77E65065A1A056C4031810B61CBD9997C1A86B15A2A732A910C5D9F583213",
            "DF46421FCE2D259BF3C864EAADF57EE479CE05DB0F50AC2487938FB3728F4475");
    }

    [Fact]
    public void DownhillJam_Congratulations_DecodesAndExportsTheIndependentPcm()
    {
        var source = LooseSource(DownhillJamBuild,
            "streams/streamsn/streams/thdj_misc/th_congratulations_01", 7_616);
        Verify(source, 13_160, false,
            "BD95B08287321CB3FFE7FFEAC9E9CBA028C9DFE83D9F1D9D5F7239C4AE423388",
            "43C74FB0BE99B0D93B16B4A1A6869642A7EBDB929F5695C686E44EB5865DC387");
    }

    [Fact]
    public void DownhillJam_SilentNewRecord_DecodesAndExportsIndependentZeroPcm()
    {
        var source = LooseSource(DownhillJamBuild,
            "streams/streamsn/streams/thdj_misc/th_newrecord_00", 3_232);
        Verify(source, 5_488, false,
            "3FFB82577358A32F3E326E45E04095B2B51FC49C1DFAED08672F90428587F70F",
            "7D9C8BCED65EAC807B722D43BEED5E1ACF1DA3B3ADA15628A410F4C42AAEA441",
            true);
    }

    [Fact]
    public void ProvingGround_EnglishOwnedGrowl_DecodesAndExportsTheIndependentPcm()
    {
        var source = EnglishWadSource(@"\streams\animals\growl", 139, 3_776);
        Verify(source, 6_440, false,
            "86BD29F4E21709ABFDE9FA8D39AD6C68B81B84F768F84673E6C09AA1AAF60B18",
            "6F0652E09C4D3667D166F5ED24338F67CF9134385707A82BAE368C1E2D9DA431");
    }

    [Fact]
    public void ProvingGround_EnglishOwnedPigeons_DecodesTheStoredStreamOnce()
    {
        var source = EnglishWadSource(@"\streams\ambiences\pigeons_cooing", 70, 139_552);
        Verify(source, 244_048, true,
            "6C3D14C1E193E5D4CD0BF9C1E78E679DEAAF2C547FEA6260FCA96714113775AA",
            "CA61CC33CF23221E9E72B5A5D6E6C70AB184857DE04B2204A65859DF251E82A1");
    }

    private static void Verify(
        SourceRange source, int sampleCount, bool isLooping, string sourceSha256, string pcmSha256,
        bool expectedSilence = false)
    {
        var encoded = ReadRange(source);
        var original = (byte[])encoded.Clone();
        Assert.Equal(sourceSha256, Hash(encoded));
        Assert.Equal(sampleCount, checked((int)BinaryPrimitives.ReadUInt32BigEndian(encoded)));
        Assert.Equal(SampleRate, checked((int)BinaryPrimitives.ReadUInt32BigEndian(encoded.AsSpan(8))));
        Assert.Equal(isLooping ? 1 : 0, BinaryPrimitives.ReadUInt16BigEndian(encoded.AsSpan(12)));
        Assert.Equal(96 + (sampleCount + 13L) / 14 * 8, encoded.LongLength);
        var predictors = new HashSet<int>();
        for (var frame = 96; frame < encoded.Length; frame += 8)
        {
            predictors.Add(encoded[frame] >> 4);
        }

        Assert.Equal(expectedSilence ? [0] : Enumerable.Range(0, 8), predictors.Order());

        var probe = WiiDspAudio.Probe(encoded);
        Assert.NotNull(probe);
        Assert.Equal(sampleCount, probe.SampleCount);
        Assert.Equal(SampleRate, probe.SampleRate);
        // Header flag only. In particular, the pigeons fixture does not prove
        // authored loop-point playback, smpl emission, or runtime repetitions.
        Assert.Equal(isLooping, probe.IsLooping);
        Assert.Equal(sampleCount / (double)SampleRate, probe.DurationSeconds, 12);

        var pcm = WiiDspAudio.Decode(encoded);
        Assert.Equal(sampleCount, pcm.Length);
        if (expectedSilence)
        {
            Assert.All(encoded.AsSpan(0x1C, 32).ToArray(), static value => Assert.Equal((byte)0, value));
            Assert.All(encoded.AsSpan(0x60).ToArray(), static value => Assert.Equal((byte)0, value));
            Assert.All(pcm, static sample => Assert.Equal((short)0, sample));
        }
        else
        {
            Assert.Contains(pcm, static sample => sample != 0);
        }

        var littleEndianPcm = new byte[checked(sampleCount * sizeof(short))];
        for (var sample = 0; sample < pcm.Length; sample++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(littleEndianPcm.AsSpan(sample * sizeof(short)), pcm[sample]);
        }

        Assert.Equal(pcmSha256, Hash(littleEndianPcm));
        Assert.Equal(original, encoded);

        using var output = new CompressedAudioCancellationDirectory();
        var result = HandheldAudioFormatSupport.ConvertToWav("DSP", encoded, "fixture", output.Path);
        Assert.NotNull(result);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        var wavPath = Path.Combine(output.Path, "fixture.wav");
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(wavPath, SampleRate, 1));
        var wav = File.ReadAllBytes(wavPath);
        Assert.True(wav.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(wav.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        Assert.Equal(wav.LongLength - 8, BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(4)));
        Assert.True(RiffWaveReader.TryRead(wav, out var layout));
        Assert.Equal(1, layout.FormatTag);
        Assert.Equal(1, layout.Channels);
        Assert.Equal(SampleRate, layout.SampleRate);
        Assert.Equal(SampleRate * sizeof(short), layout.AvgBytesPerSec);
        Assert.Equal(sizeof(short), layout.BlockAlign);
        Assert.Equal(16, layout.BitsPerSample);
        Assert.Equal(littleEndianPcm.Length, layout.DataLength);
        Assert.Equal((uint)littleEndianPcm.Length,
            BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(layout.DataOffset - 4)));
        var wavPcm = wav.AsSpan(layout.DataOffset, layout.DataLength);
        Assert.Equal(pcmSha256, Hash(wavPcm));
        Assert.True(wavPcm.SequenceEqual(littleEndianPcm));
        Assert.Equal(original, encoded);
        Assert.Equal(original, ReadRange(source));
        Assert.Equal([wavPath], Directory.GetFiles(output.Path));
        Assert.Empty(Directory.GetDirectories(output.Path));
    }

    private SourceRange LooseSource(string build, string relativePath, int length)
    {
        var path = BuildFile(build, relativePath);
        Assert.Equal(length, new FileInfo(path).Length);
        return new SourceRange(path, 0, length);
    }

    private SourceRange EnglishWadSource(string expectedName, uint sector, int length)
    {
        // The English index is explicit. Generic streamsn.HED fallback is not
        // ownership evidence for this language-specific WAD layout.
        var hedPath = BuildFile(ProvingGroundBuild, "streams/streamsne.hed");
        var wadPath = BuildFile(ProvingGroundBuild, "streams/streamsn.wad");
        var matches = 0;
        using var index = new BinaryReader(File.OpenRead(hedPath), Encoding.ASCII);
        for (var entry = 0; entry < 10; entry++)
        {
            Assert.True(index.BaseStream.Length - index.BaseStream.Position >= 8);
            var rawSector = index.ReadUInt32();
            Assert.NotEqual(uint.MaxValue, rawSector);
            var rawSize = index.ReadUInt32();
            var name = new List<byte>();
            while (true)
            {
                Assert.True(index.BaseStream.Position < index.BaseStream.Length);
                var value = index.ReadByte();
                if (value == 0)
                {
                    break;
                }

                Assert.InRange(value, (byte)0x20, (byte)0x7E);
                Assert.True(name.Count < 256, "A bounded HED fixture name did not terminate.");
                name.Add(value);
            }

            var aligned = checked((index.BaseStream.Position + 3) & ~3L);
            Assert.True(aligned <= index.BaseStream.Length);
            index.BaseStream.Position = aligned;
            if (!Encoding.ASCII.GetString(name.ToArray()).Equals(expectedName, StringComparison.Ordinal))
            {
                continue;
            }

            matches++;
            Assert.Equal(sector, rawSector);
            Assert.Equal((uint)length, rawSize); // Also excludes an external/NO_WAD entry.
        }

        Assert.Equal(1, matches);
        var offset = checked((long)sector * 2048);
        Assert.True(offset + length <= new FileInfo(wadPath).Length);
        return new SourceRange(wadPath, offset, length);
    }

    private string BuildFile(string build, string relativePath)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds not available");
        var directory = Path.Combine(paths.SampleBuildsDir!, build);
        Assert.SkipWhen(!Directory.Exists(directory), $"Fixed fixture build not available: {build}");
        var path = Path.Combine(directory, relativePath);
        Assert.True(File.Exists(path), $"Missing fixed corpus fixture: {path}");
        return path;
    }

    private static byte[] ReadRange(SourceRange source)
    {
        using var input = File.OpenRead(source.Path);
        Assert.InRange(source.Length, 1, 140_000);
        Assert.True(source.Offset >= 0 && source.Offset + source.Length <= input.Length);
        input.Position = source.Offset;
        var data = new byte[source.Length];
        input.ReadExactly(data);
        return data;
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private sealed record SourceRange(string Path, long Offset, int Length);
}