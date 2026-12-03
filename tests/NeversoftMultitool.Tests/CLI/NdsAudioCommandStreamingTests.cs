// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.CommandLine;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Nds;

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

    /// <summary>Exports each original nested audio member once and preserves its authored PCM and source ROM.</summary>
    [Fact]
    public async Task CartridgeExportsOneWavePerNestedAudioOccurrence()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var source = Path.Combine(directory.Path, "original.nds");
        var destination = Path.Combine(directory.Path, "output");
        var effect = NdsAudioCommandStreamingFixtures.Create("HWAS");
        var music = NdsAudioCommandStreamingFixtures.Create("STRM");
        // Both INFO records refer to the same FAT entry and must yield only one audio occurrence.
        var sdat = SdatRetainedFixture.Create([music.Input], [(7, 0, "music"), (7, 0, "music_alias")]);
        var rom = CreateAudioCartridge(effect.Input, sdat.Bytes);
        await File.WriteAllBytesAsync(source, rom, token);

        var command = Program.BuildRootCommand().Parse(["audio", source, "-o", destination, "-r", "12345"]);
        Assert.Empty(command.Errors);
        var result = -1;
        var text = CliConsoleCapture.Run(() => result = command.Invoke(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false
        }));

        Assert.Equal(0, result);
        Assert.Contains("Found 2 audio file(s)", text, StringComparison.Ordinal);
        Assert.Contains("Converted 2/2 files (2 WAV files, 0 failed) in ", text, StringComparison.Ordinal);
        Assert.Equal(["cs01sound.wav", "music.wav"],
            Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(destination, file)).Order(StringComparer.Ordinal));
        var effectWave = await File.ReadAllBytesAsync(Path.Combine(destination, "cs01sound.wav"), token);
        var musicWave = await File.ReadAllBytesAsync(Path.Combine(destination, "music.wav"), token);
        Assert.Equal(22019, BinaryPrimitives.ReadInt32LittleEndian(effectWave.AsSpan(24)));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(musicWave.AsSpan(24)));
        Assert.Equal(effect.Wave, effectWave);
        Assert.Equal(music.Wave, musicWave);
        AssertOriginal(source, rom);
    }

    [Theory]
    [InlineData("main.gob::STRM\\CS01SOUND.HWAS", "cs01sound.wav", null)]
    [InlineData("sound_stream.sdat::strm/music.strm", "music.wav", null)]
    [InlineData("main.gob::strm/missing.hwas", null, "No Nintendo DS archive member matches")]
    [InlineData("sound_stream.sdat::strm/duplicate.strm", null, "Multiple Nintendo DS archive members match")]
    [InlineData("main.gob::../cs01sound.hwas", null, "cannot traverse")]
    public async Task CartridgeEntrySelectionWritesOnlyTheExactOccurrence(string selector, string? waveName,
        string? error)
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var source = Path.Combine(directory.Path, "original.nds");
        var destination = Path.Combine(directory.Path, "output");
        var effect = NdsAudioCommandStreamingFixtures.Create("HWAS");
        var music = NdsAudioCommandStreamingFixtures.Create("STRM");
        var sdat = SdatRetainedFixture.Create([music.Input, music.Input, music.Input],
            [(7, 0, "music"), (7, 1, "duplicate"), (7, 2, "duplicate")]);
        var rom = CreateAudioCartridge(effect.Input, sdat.Bytes);
        await File.WriteAllBytesAsync(source, rom, token);

        var command = Program.BuildRootCommand().Parse(["audio", source, "--entry", selector, "-o", destination]);
        Assert.Empty(command.Errors);
        var result = -1;
        var text = CliConsoleCapture.Run(() => result = command.Invoke(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false
        }));

        AssertOriginal(source, rom);
        if (waveName is null)
        {
            Assert.Equal(1, result);
            Assert.Contains(error!, text, StringComparison.Ordinal);
            Assert.False(Directory.Exists(destination));
            return;
        }

        Assert.Equal(0, result);
        var wavePath = Assert.Single(Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(destination, waveName), wavePath);
        Assert.Equal(waveName == "music.wav" ? music.Wave : effect.Wave,
            await File.ReadAllBytesAsync(wavePath, token));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task FolderExportsCartridgeAndLooseAudioWithIndependentSourceProtection(bool aliasLooseInput,
        bool aliasCartridge)
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var input = Path.Combine(directory.Path, "input");
        var outputDirectory = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        var cartridgePath = Path.Combine(input, "original.NDS");
        var otherCartridgePath = Path.Combine(input, "second.nds");
        var loosePath = Path.Combine(input, "original.hwas");
        var effect = NdsAudioCommandStreamingFixtures.Create("HWAS");
        var music = NdsAudioCommandStreamingFixtures.Create("STRM");
        var sdat = SdatRetainedFixture.Create([music.Input], [(7, 0, "music")]);
        var rom = CreateAudioCartridge(effect.Input, sdat.Bytes);
        await File.WriteAllBytesAsync(cartridgePath, rom, token);
        await File.WriteAllBytesAsync(otherCartridgePath, rom, token);
        await File.WriteAllBytesAsync(loosePath, effect.Input, token);

        var cartridgeOutput = Path.Combine(outputDirectory, "original_nds");
        var effectOutput = Path.Combine(cartridgeOutput, "cs01sound.wav");
        var musicOutput = Path.Combine(cartridgeOutput, "music.wav");
        var otherMusicOutput = Path.Combine(outputDirectory, "second", "music.wav");
        var looseOutput = Path.Combine(outputDirectory, "original.wav");
        var unrelatedOutput = Path.Combine(outputDirectory, "original_preview.wav");
        Directory.CreateDirectory(outputDirectory);
        File.Copy(cartridgePath, unrelatedOutput);
        if (aliasLooseInput)
        {
            Directory.CreateDirectory(cartridgeOutput);
            File.Copy(loosePath, musicOutput);
        }
        else if (aliasCartridge)
        {
            File.Copy(cartridgePath, looseOutput);
        }

        var result = -1;
        var text = CliConsoleCapture.Run(() => result = AudioCommand.Execute(input, outputDirectory, false, 12345,
            cancellationToken: token));

        Assert.Equal(aliasLooseInput || aliasCartridge ? 1 : 0, result);
        Assert.Equal(aliasCartridge ? rom : effect.Wave, await File.ReadAllBytesAsync(looseOutput, token));
        if (aliasLooseInput || aliasCartridge)
        {
            Assert.Contains("protected source file", text, StringComparison.Ordinal);
            Assert.False(File.Exists(effectOutput));
        }
        else
        {
            Assert.Equal(effect.Wave, await File.ReadAllBytesAsync(effectOutput, token));
        }

        if (aliasCartridge)
        {
            Assert.False(File.Exists(musicOutput));
            Assert.False(File.Exists(otherMusicOutput));
        }
        else
        {
            Assert.Equal(aliasLooseInput ? effect.Input : music.Wave, await File.ReadAllBytesAsync(musicOutput, token));
            Assert.Equal(music.Wave, await File.ReadAllBytesAsync(otherMusicOutput, token));
        }

        AssertOriginal(cartridgePath, rom);
        AssertOriginal(otherCartridgePath, rom);
        AssertOriginal(loosePath, effect.Input);
        AssertOriginal(unrelatedOutput, rom);
    }

    /// <summary>Writes a CRC-valid Nitro root containing one original-format GOB/GFC pair and one SDAT.</summary>
    /// <param name="hwas">The single stored chunk and logical GOB member.</param>
    /// <param name="sdat">The encoded SDAT archive.</param>
    /// <returns>The synthetic cartridge bytes.</returns>
    private static byte[] CreateAudioCartridge(byte[] hwas, byte[] sdat)
    {
        var gfc = new byte[48];
        BinaryPrimitives.WriteUInt32BigEndian(gfc, GobIndex.Magic);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(4), (uint)hwas.Length);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(16), (uint)hwas.Length);
        BinaryPrimitives.WriteUInt16BigEndian(gfc.AsSpan(26), GobIndex.ChainEnd);
        gfc[28] = GobCodec.Stored;
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(32), GobCodec.Adler0(hwas));
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(36), 0x0D3CA5E4); // .\strm\cs01sound.hwas
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(40), (uint)hwas.Length);

        const int fntOffset = 0x200;
        const int fatOffset = 0x280;
        var rom = new byte[0x8000];
        "AUDIO"u8.CopyTo(rom);
        "ZZZE"u8.CopyTo(rom.AsSpan(0x0C));
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0x40), fntOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0x44), fatOffset - fntOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0x48), fatOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0x4C), 24);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(0x15C), 0xCF56);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(0x15E), 0xA169); // CRC-16 of the fixed header above.
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(fntOffset), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(fntOffset + 6), 1);

        var nameOffset = fntOffset + 8;
        var entryOffset = fatOffset;
        var payloadOffset = 0x300;
        (string Name, byte[] Payload)[] files = [("main.gob", hwas), ("main.gfc", gfc), ("sound_stream.sdat", sdat)];
        foreach (var (name, payload) in files)
        {
            rom[nameOffset++] = (byte)name.Length;
            nameOffset += Encoding.ASCII.GetBytes(name, rom.AsSpan(nameOffset));
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(entryOffset), (uint)payloadOffset);
            payload.CopyTo(rom.AsSpan(payloadOffset));
            payloadOffset += payload.Length;
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(entryOffset + 4), (uint)payloadOffset);
            entryOffset += 8;
        }
        return rom;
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
