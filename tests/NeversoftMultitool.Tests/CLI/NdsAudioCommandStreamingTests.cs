// SPDX-License-Identifier: 0BSD

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks actual disambiguated NDS CLI callers without external codecs or a Windows interface.</summary>
/// <param name="output">Records the warmed synchronous caller's measured managed allocation.</param>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class NdsAudioCommandStreamingTests(ITestOutputHelper output)
{
    /// <summary>Retains independently known planned names, exact PCM, authored rates and batch accounting for each NDS family.</summary>
    /// <param name="format">The admitted source wave family.</param>
    /// <param name="expectedName">The literal SHA-256 suffix for the original lowercase source filename.</param>
    [Theory]
    [InlineData("SWAV", "same_03d0caa8.wav")]
    [InlineData("STRM", "same_6eda6cd8.wav")]
    [InlineData("HWAS", "same_d8bd3043.wav")]
    public async Task DuplicateStemPreservesNdsPcmNamesAndCommandAccounting(string format, string expectedName)
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        var fixture = NdsAudioCommandStreamingFixtures.Create(format);
        var sourcePath = Path.Combine(input, "same." + format.ToLowerInvariant());
        var wavePath = Path.Combine(input, "same.wav");
        await File.WriteAllBytesAsync(sourcePath, fixture.Input, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(wavePath, fixture.Wave, TestContext.Current.CancellationToken);
        var result = -1;

        var text = CliConsoleCapture.Run(() => result = AudioCommand.Execute(input, destination, true, 12345,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(0, result);
        Assert.Contains("Found 2 audio file(s)", text, StringComparison.Ordinal);
        Assert.Contains("Converted 2/2 files (2 WAV files, 0 failed) in ", text, StringComparison.Ordinal);
        Assert.Contains("same." + format.ToLowerInvariant() + ": OK", text, StringComparison.Ordinal);
        Assert.Contains("same.wav: OK", text, StringComparison.Ordinal);
        Assert.Equal(new[] { expectedName, "same_d1bf935f.wav" }.Order(StringComparer.Ordinal),
            Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories)
                .Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(fixture.Wave, await File.ReadAllBytesAsync(Path.Combine(destination, expectedName),
            TestContext.Current.CancellationToken));
        Assert.Equal(fixture.Wave, await File.ReadAllBytesAsync(Path.Combine(destination, "same_d1bf935f.wav"),
            TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(destination, "same.wav")));
        AssertOriginal(sourcePath, fixture.Input);
        AssertOriginal(wavePath, fixture.Wave);
    }

    /// <summary>Detects complete encoded/PCM buffering in the actual synchronous renamed HWAS CLI branch.</summary>
    /// <remarks>Fixture creation, warmup and streaming output/source verification stay outside the same-thread
    /// allocation interval. The four-MiB bound is deliberately generous for bounded conversion, but below the
    /// previous one-MiB encoded array plus four-MiB complete PCM array. This is not a process-memory benchmark.</remarks>
    [Fact]
    public void DisambiguatedHwasCallerAvoidsWholeEncodedAndPcmAllocations()
    {
        const int payloadBytes = 1024 * 1024;
        const long maximumAllocations = 4 * 1024 * 1024;
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, "original.hwas");
        var destination = Path.Combine(directory.Path, "output");
        NdsAudioCommandStreamingFixtures.WriteSilentHwas(source, payloadBytes,
            TestContext.Current.CancellationToken);
        var sourceHash = HashExclusive(source);
        var method = typeof(AudioCommand).GetMethod("ConvertFile", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(method);
        object?[] warmArguments = [source, ".hwas", "warm.disambiguated", destination, 12345, null,
            TestContext.Current.CancellationToken];
        Assert.True(InvokeConvertFile(method, warmArguments).Success);
        object?[] measuredArguments = [source, ".hwas", "planned.disambiguated", destination, 12345, null,
            TestContext.Current.CancellationToken];

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = InvokeConvertFile(method, measuredArguments);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        output.WriteLine($"Warmed disambiguated HWAS CLI caller allocated {allocated:N0} managed bytes for " +
            $"{payloadBytes:N0} encoded audio bytes and {payloadBytes * 4L:N0} PCM bytes.");
        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Null(result.ErrorMessage);
        Assert.InRange(allocated, 0, maximumAllocations);
        NdsAudioCommandStreamingFixtures.AssertSilentWave(Path.Combine(destination, "planned.disambiguated.wav"),
            payloadBytes, TestContext.Current.CancellationToken);
        Assert.Equal(sourceHash, HashExclusive(source));
        Assert.Equal(512 + payloadBytes, new FileInfo(source).Length);
    }

    /// <summary>Invokes the existing private CLI seam without adding a public testing API or masking its failures.</summary>
    /// <param name="method">The actual synchronous command conversion method.</param>
    /// <param name="arguments">Original path, extension, deliberately changed stem, options and token.</param>
    /// <returns>The original conversion result after its source cursor retires.</returns>
    private static AudioConvertResult InvokeConvertFile(MethodInfo method, object?[] arguments)
    {
        try { return Assert.IsType<AudioConvertResult>(method.Invoke(null, arguments)); }
        catch (TargetInvocationException error) when (error.InnerException is { } original)
        {
            ExceptionDispatchInfo.Throw(original);
            throw;
        }
    }

    /// <summary>Proves each tiny original stays byte-exact and is no longer held by a conversion cursor.</summary>
    /// <param name="path">The original input opened with exclusive sharing.</param>
    /// <param name="expected">The tiny independent original content.</param>
    private static void AssertOriginal(string path, byte[] expected)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(expected.Length, input.Length);
        var actual = new byte[expected.Length];
        input.ReadExactly(actual);
        Assert.Equal(expected, actual);
    }

    /// <summary>Hashes a large original through bounded storage while proving its conversion cursor has closed.</summary>
    /// <param name="path">The exclusively reopened source, never copied into a complete managed array.</param>
    /// <returns>The source's complete SHA-256 digest.</returns>
    private static byte[] HashExclusive(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 64 * 1024,
            FileOptions.SequentialScan);
        return SHA256.HashData(input);
    }
}
