using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks actual common conversion against synthetic rates, retained bytes, companions and cancellation.</summary>
public sealed class AudioConversionOperationTests
{
    /// <summary>GUI Auto keeps authored tone rates while the explicit CLI default stays 11025.</summary>
    /// <param name="rate">The caller's already-resolved VAB option.</param>
    /// <param name="expectedRate">The rate that must be written into the decoded WAV header.</param>
    [Theory]
    [InlineData(0, 44100)]
    [InlineData(11025, 11025)]
    [InlineData(32000, 32000)]
    public async Task VabPreservesCallerRateAndBorrowedSource(int rate, int expectedRate)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = SfxTestBuilder.CreateVab([16]);
        var original = data.ToArray();
        using var source = new AudioConversionTestSource("original.vab", data);
        var request = new AudioConversionRequest(source, source.EntryName, "VAB", directory.Path, "planned", rate);

        var result = await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(expectedRate, ReadWaveRate(System.IO.Path.Combine(directory.Path, "planned", "001.wav")));
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(original, data);
    }

    /// <summary>Prepared payloads cannot reopen a physical name or consume a different archive payload.</summary>
    [Fact]
    public void PreparedPayloadWinsOverSourcePathAndCurrentBytes()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.vag", [1],
            System.IO.Path.Combine(directory.Path, "absent", "original.vag"));
        var request = new AudioConversionRequest(source, source.EntryName, "VAG", directory.Path, "original", 32000)
        {
            Payload = new byte[16]
        };

        var result = AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(32000, ReadWaveRate(System.IO.Path.Combine(directory.Path, "original.wav")));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A physical bank keeps its stream route instead of materializing through the source's byte fallback.</summary>
    [Fact]
    public void PhysicalBankDoesNotReadCompatibilityPayload()
    {
        using var directory = new AudioConversionTestDirectory();
        var input = System.IO.Path.Combine(directory.Path, "original.vab");
        File.WriteAllBytes(input, SfxTestBuilder.CreateVab([16]));
        using var source = new AudioConversionTestSource("original.vab", [1], input);
        var request = new AudioConversionRequest(source, source.EntryName, "VAB", directory.Path, "original", 11025);

        var result = AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(11025, ReadWaveRate(System.IO.Path.Combine(directory.Path, "original", "001.wav")));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>KVAG keeps its authored rate unless the CLI supplies an explicit override.</summary>
    /// <param name="rate">The effective caller option.</param>
    /// <param name="expectedRate">The expected decoded rate.</param>
    [Theory]
    [InlineData(0, 22050)]
    [InlineData(32000, 32000)]
    public void KvagPreservesEffectiveRate(int rate, int expectedRate)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = new byte[16];
        "KVAG"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 22050);
        using var source = new AudioConversionTestSource("original.kvag", data);

        var result = AudioConversionOperation.Execute(new AudioConversionRequest(source, source.EntryName,
            "KVAG", directory.Path, "planned", rate), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(expectedRate, ReadWaveRate(System.IO.Path.Combine(directory.Path, "planned.wav")));
    }

    /// <summary>Archive XMA uses the original bank name for its exact companion lookup, never the output stem.</summary>
    [Fact]
    public void MissingXmaCompanionKeepsSkippedResultAndOriginalIdentity()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original_xma.wad", [1, 2, 3]);
        var output = System.IO.Path.Combine(directory.Path, "not-created");

        var result = AudioConversionOperation.Execute(new AudioConversionRequest(source, source.EntryName,
            "THAW XMA", output, "renamed"), TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.False(result.Success);
        Assert.Equal("Matching XMA .dat index not found", result.ErrorMessage);
        Assert.Equal("original_xma.dat", Assert.Single(source.CompanionNames));
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>A source-backed SEQ preserves original companion naming after an unrelated output rename.</summary>
    [Fact]
    public void SeqUsesOriginalCompanionNamespaceAfterOutputRename()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("Song.With.Dots.SEQ", []);
        byte[] seq = [(byte)'p', (byte)'Q', (byte)'E', (byte)'S', 0, 0, 0, 1,
            0x01, 0xE0, 0x07, 0xA1, 0x20, 4, 2, 0, 0xFF, 0x2F, 0];
        var request = new AudioConversionRequest(source, source.EntryName, "SEQ", directory.Path, "renamed")
        {
            Payload = seq
        };

        var result = AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal("No same-stem .vab bank beside the SEQ", result.ErrorMessage);
        Assert.Equal("Song.With.Dots.vab", Assert.Single(source.CompanionNames));
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Already-canceled execution must not open input, consult companions or create a destination.</summary>
    [Fact]
    public async Task PreCanceledExecutionLeavesInputAndOutputUntouched()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.vag", new byte[16]);
        var output = System.IO.Path.Combine(directory.Path, "not-created");
        var request = new AudioConversionRequest(source, source.EntryName, "VAG", output, "planned");
        var token = new CancellationToken(true);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AudioConversionOperation().ExecuteAsync(request, token));

        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, source.Reads);
        Assert.Empty(source.CompanionNames);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Shared ordered execution retains successful output when the next input returns an ordinary decoder failure.</summary>
    [Fact]
    public async Task SequentialExecutionPreservesSuccessAlongsideDecoderFailure()
    {
        using var directory = new AudioConversionTestDirectory();
        using var good = new AudioConversionTestSource("same.vag", new byte[16]);
        using var bad = new AudioConversionTestSource("same.vag", [1]);
        var requests = new SequentialOperationRequest<AudioConversionRequest, AudioConvertResult>([
            new(good, good.EntryName, "VAG", directory.Path, "first"),
            new(bad, bad.EntryName, "VAG", directory.Path, "second")]);

        var results = await new SequentialOperation<AudioConversionRequest, AudioConvertResult>(new AudioConversionOperation())
            .ExecuteAsync(requests, TestContext.Current.CancellationToken);

        Assert.Equal(2, results.Count);
        Assert.True(results[0].Result.Success);
        Assert.False(results[1].Result.Success);
        Assert.Equal("File too small to contain audio data", results[1].Result.ErrorMessage);
        Assert.Equal(22050, ReadWaveRate(System.IO.Path.Combine(directory.Path, "first.wav")));
        Assert.False(File.Exists(System.IO.Path.Combine(directory.Path, "second.wav")));
        Assert.False(good.Disposed);
        Assert.False(bad.Disposed);
    }

    /// <summary>Reads the actual PCM WAV header emitted by conversion.</summary>
    /// <param name="path">The expected output file.</param>
    /// <returns>The serialized sample rate after validating RIFF/WAVE identity.</returns>
    private static int ReadWaveRate(string path)
    {
        var data = File.ReadAllBytes(path);
        Assert.True(data.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(data.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        return BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24, 4));
    }
}
