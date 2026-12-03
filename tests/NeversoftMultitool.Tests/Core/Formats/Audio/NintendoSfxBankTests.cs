// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class NintendoSfxBankTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailLoveParkExportsTheOriginalSoundAtTheGameDefaultRate()
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)",
            "sounds", "pak", "z_Love_sfx.pak.ngc");
        Assert.SkipWhen(!File.Exists(path), "Original Love Park sound bank unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var bank = NintendoSfxBank.Open(path, token);
        Assert.Equal(40, bank.Samples.Count);
        var sample = Assert.Single(bank.Samples, s => s.Checksum == 0xF27829EA);
        Assert.Null(sample.Frequency);
        Assert.Equal(0, sample.Offset);
        Assert.Equal(12048, sample.Size);
        Assert.Equal(24096, sample.Nibbles);
        Assert.Equal(21084, sample.SampleCount);

        using var output = new AudioConversionTestDirectory();
        var converted = bank.Export(sample, "love_first", output.Path, token);
        Assert.True(converted.Success, converted.ErrorMessage);
        var wav = File.ReadAllBytes(Path.Combine(output.Path, "love_first.wav"));
        Assert.True(wav.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(44 + 21084 * sizeof(short), wav.Length);
        Assert.True(wav.AsSpan(44).ContainsAnyExcept((byte)0));
    }
}
