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
        var bank = NintendoSfxBank.Open(path, token);
        Assert.Equal(40, bank.Samples.Count);
        var sample = Assert.Single(bank.Samples, s => s.Checksum == 0xF27829EA);
        Assert.Null(sample.Frequency);
        Assert.Equal(0, sample.Offset);
        Assert.Equal(12048, sample.Size);
        Assert.Equal(24096, sample.Nibbles);
        Assert.Equal(21084, sample.SampleCount);

        using var output = new AudioConversionTestDirectory();
        var converted = WiiDspAudio.ConvertToWav(bank.GetSampleSource(0), "love_first", output.Path, token);
        Assert.True(converted.Success, converted.ErrorMessage);
        var wav = File.ReadAllBytes(Path.Combine(output.Path, "love_first.wav"));
        Assert.True(wav.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(44 + 21084 * sizeof(short), wav.Length);
        Assert.True(wav.AsSpan(44).ContainsAnyExcept((byte)0));
    }

    /// <summary>The bank holds no handle between reads: a sound's stream owns the file it opened, and only that.</summary>
    [Fact]
    public void BankHoldsItsFileOnlyWhileASoundIsRead()
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)",
            "sounds", "pak", "z_Love_sfx.pak.ngc");
        Assert.SkipWhen(!File.Exists(path), "Original Love Park sound bank unavailable.");
        var token = TestContext.Current.CancellationToken;
        var bank = NintendoSfxBank.Open(path, token);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Opened, read and closed: nothing of the bank's stays open.
        }

        using (var sound = bank.GetSampleSource(0).OpenRead(token))
        {
            Assert.Throws<IOException>(() =>
                File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None).Dispose());
            Assert.NotEqual(-1, sound.ReadByte());
        }

        File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
    }

    [CorpusFact]
    public void RetailDownhillJamHeadzoneUsesItsCentralScriptAndIndependentSampleCursors()
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)",
            "sounds", "pak", "z_sf_headzone_sfx.pak.ngc");
        Assert.SkipWhen(!File.Exists(path), "Original Downhill Jam San Francisco headzone sound bank unavailable.");
        var token = TestContext.Current.CancellationToken;
        var bank = NintendoSfxBank.Open(path, token);
        Assert.Contains(bank.ProtectedPaths, source => source?.EndsWith("qb.pak.ngc", StringComparison.OrdinalIgnoreCase) == true);
        var firstSource = bank.GetSampleSource(0);
        var secondSource = bank.GetSampleSource(1);
        Assert.Equal(firstSource.Sample.Frequency ?? 22_050, firstSource.SampleRate);
        Assert.Equal(secondSource.Sample.Frequency ?? 22_050, secondSource.SampleRate);
        using var first = firstSource.OpenRead(token);
        using var second = secondSource.OpenRead(token);
        using var original = File.OpenRead(path);
        first.Position = WiiDspAudio.HeaderSize;
        second.Position = WiiDspAudio.HeaderSize;
        original.Position = firstSource.Sample.Offset;
        Assert.Equal(original.ReadByte(), first.ReadByte());
        original.Position = secondSource.Sample.Offset;
        Assert.Equal(original.ReadByte(), second.ReadByte());
        original.Position = firstSource.Sample.Offset + 1;
        Assert.Equal(original.ReadByte(), first.ReadByte());
    }
}
