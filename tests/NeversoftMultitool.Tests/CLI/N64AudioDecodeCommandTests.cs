using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

public sealed class N64AudioDecodeCommandTests(TestPaths paths)
{
    [Fact]
    public void Command_RequiredOptionsAndValidationFailures_DoNotCreateOutput()
    {
        using var temp = new TempDirectory();
        var (pointerData, waveData) = N64SoundToolsBankTests.BuildPair(0, 0);
        var pointerPath = Path.Combine(temp.Path, "bank.ptr.n64");
        var wavePath = Path.Combine(temp.Path, "waves.wbk");
        File.WriteAllBytes(pointerPath, pointerData);
        File.WriteAllBytes(wavePath, waveData);

        string[][] missingRequiredCases =
        [
            [
                pointerPath, "--wave", wavePath, "--sample-rate", "32000", "-o",
                Path.Combine(temp.Path, "missing-index.wav")
            ],
            [pointerPath, "--wave", wavePath, "--index", "0", "-o", Path.Combine(temp.Path, "missing-rate.wav")],
            [pointerPath, "--wave", wavePath, "--index", "0", "--sample-rate", "32000"]
        ];
        foreach (var arguments in missingRequiredCases)
        {
            Assert.NotEqual(0, N64AudioDecodeCommand.Create().Parse(arguments).Invoke());
        }

        Assert.NotEqual(0, N64AudioDecodeCommand.Create().Parse([
            pointerPath, "--wave", wavePath,
            "--index", "0", "--effect", "0", "--sample-rate", "32000",
            "-o", Path.Combine(temp.Path, "two-selections.wav")
        ]).Invoke());
        Assert.NotEqual(0, N64AudioDecodeCommand.Create().Parse([
            pointerPath, "-o", Path.Combine(temp.Path, "no-selection.wav")
        ]).Invoke());
        Assert.NotEqual(0, N64AudioDecodeCommand.Create().Parse([
            pointerPath, "--effect", "0", "-o", Path.Combine(temp.Path, "standalone-effect.wav")
        ]).Invoke());
        Assert.NotEqual(0, N64AudioDecodeCommand.Create().Parse([
            pointerPath, "--cue-bank", "sfx/000.sfx.n64",
            "-o", Path.Combine(temp.Path, "missing-cue-index.wav")
        ]).Invoke());
        Assert.NotEqual(0, N64AudioDecodeCommand.Create().Parse([
            pointerPath, "--cue-index", "0",
            "-o", Path.Combine(temp.Path, "missing-cue-bank.wav")
        ]).Invoke());
        Assert.NotEqual(0, N64AudioDecodeCommand.Create().Parse([
            pointerPath, "--effect", "0", "--cue-bank", "sfx/000.sfx.n64",
            "--cue-index", "0", "-o", Path.Combine(temp.Path, "effect-and-cue.wav")
        ]).Invoke());
        Assert.NotEqual(0, N64AudioDecodeCommand.Create().Parse([
            pointerPath, "--cue-bank", "sfx/000.sfx.n64", "--cue-index", "0",
            "--sample-rate", "32000", "-o", Path.Combine(temp.Path, "cue-rate.wav")
        ]).Invoke());
        Assert.NotEqual(0, N64AudioDecodeCommand.Create().Parse([
            pointerPath, "--wave", wavePath, "--cue-bank", "sfx/000.sfx.n64",
            "--cue-index", "0", "-o", Path.Combine(temp.Path, "cue-wave.wav")
        ]).Invoke());
        Assert.Empty(Directory.GetFiles(temp.Path, "*.wav", SearchOption.AllDirectories));

        foreach (var sampleRate in new[] { int.MinValue, -1, 0, 192_001, int.MaxValue })
        {
            var output = Path.Combine(temp.Path, $"rate-{sampleRate}.wav");
            Assert.Equal(1, N64AudioDecodeCommand.Execute(
                pointerPath, wavePath, 0, sampleRate, output, TestContext.Current.CancellationToken));
            Assert.False(File.Exists(output));
        }

        foreach (var index in new[] { int.MinValue, -1, 3, int.MaxValue })
        {
            var output = Path.Combine(temp.Path, $"index-{index}.wav");
            Assert.Equal(1, N64AudioDecodeCommand.Execute(
                pointerPath, wavePath, index, 32_000, output, TestContext.Current.CancellationToken));
            Assert.False(File.Exists(output));
        }

        var noWaveOutput = Path.Combine(temp.Path, "missing-wave.wav");
        Assert.Equal(1, N64AudioDecodeCommand.Execute(
            pointerPath, null, 0, 32_000, noWaveOutput, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(noWaveOutput));

        var malformedWave = waveData.ToArray();
        malformedWave[0x19] = 0xD0; // late frame scale 13: pair is valid, decode is not
        var malformedWavePath = Path.Combine(temp.Path, "malformed-header.wbk");
        var malformedOutput = Path.Combine(temp.Path, "malformed-header.wav");
        File.WriteAllBytes(malformedWavePath, malformedWave);
        byte[] sentinel = [0x51, 0x52, 0x53, 0x54];
        File.WriteAllBytes(malformedOutput, sentinel);
        Assert.Equal(1,
            N64AudioDecodeCommand.Execute(
                pointerPath, malformedWavePath, 0, 32_000, malformedOutput,
                TestContext.Current.CancellationToken));
        Assert.Equal(sentinel, File.ReadAllBytes(malformedOutput));

        var mismatchedWave = waveData.ToArray();
        mismatchedWave[0x22] = 1; // canonical inter-wave padding must remain zero
        var mismatchedWavePath = Path.Combine(temp.Path, "mismatched.wbk");
        var mismatchedOutput = Path.Combine(temp.Path, "mismatched.wav");
        File.WriteAllBytes(mismatchedWavePath, mismatchedWave);
        Assert.Equal(1,
            N64AudioDecodeCommand.Execute(
                pointerPath, mismatchedWavePath, 0, 32_000, mismatchedOutput,
                TestContext.Current.CancellationToken));
        Assert.False(File.Exists(mismatchedOutput));

        Assert.Equal(1, N64AudioDecodeCommand.Execute(
            pointerPath, wavePath, 0, 32_000, "\0", TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            N64AudioDecodeCommand.ValidateWavBounds(
                uint.MaxValue - uint.MaxValue % N64AdpcmDecoder.FrameSize,
                192_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            N64AudioDecodeCommand.ValidateRenderedWavBounds(-1, 22_047, 2, false));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            N64AudioDecodeCommand.ValidateRenderedWavBounds(1, 0, 2, false));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            N64AudioDecodeCommand.ValidateRenderedWavBounds(1, 22_047, 0, false));
        Assert.Throws<InvalidDataException>(() =>
            N64AudioDecodeCommand.ValidateRenderedWavBounds(
                int.MaxValue, 192_000, 2, true));
    }

    [Fact]
    public void Command_CanonicalOutputPathsCannotOverwritePointerOrWaveSources()
    {
        using var temp = new TempDirectory();
        var (pointerData, waveData) = N64SoundToolsBankTests.BuildPair(6, 1);
        var pointerPath = Path.Combine(temp.Path, "bank.ptr.n64");
        var wavePath = Path.Combine(temp.Path, "waves.wbk");
        File.WriteAllBytes(pointerPath, pointerData);
        File.WriteAllBytes(wavePath, waveData);

        var pointerAlias = Path.Combine(temp.Path, ".", "bank.ptr.n64");
        var waveAlias = Path.Combine(temp.Path, "nested", "..", "waves.wbk");
        Assert.Equal(1,
            N64AudioDecodeCommand.Execute(
                pointerPath, wavePath, 0, 32_000, pointerAlias,
                TestContext.Current.CancellationToken));
        Assert.Equal(1,
            N64AudioDecodeCommand.Execute(
                pointerPath, wavePath, 0, 32_000, waveAlias,
                TestContext.Current.CancellationToken));

        Assert.Equal(pointerData, File.ReadAllBytes(pointerPath));
        Assert.Equal(waveData, File.ReadAllBytes(wavePath));
        Assert.Equal(2, Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Command_HardLinkOutputIsRejectedWithoutMutatingPointerSource()
    {
        using var temp = new TempDirectory();
        var (pointerData, waveData) = N64SoundToolsBankTests.BuildPair(
            6, 1);
        var pointerPath = Path.Combine(temp.Path, "bank.ptr.n64");
        var wavePath = Path.Combine(temp.Path, "waves.wbk");
        var outputPath = Path.Combine(temp.Path, "hard-link.wav");
        File.WriteAllBytes(pointerPath, pointerData);
        File.WriteAllBytes(wavePath, waveData);
        Assert.SkipWhen(!TryCreateHardLink(outputPath, pointerPath),
            "hard links are unavailable on this filesystem");

        Assert.Equal(1, N64AudioDecodeCommand.Execute(
            pointerPath,
            wavePath,
            0,
            32_000,
            outputPath,
            TestContext.Current.CancellationToken));

        Assert.Equal(pointerData, File.ReadAllBytes(pointerPath));
        Assert.Equal(pointerData, File.ReadAllBytes(outputPath));
        Assert.Empty(Directory.GetFiles(temp.Path, ".*.tmp"));
    }

    [Fact]
    public void Command_SymbolicLinkOutputIsRejectedWithoutMutatingPointerSource()
    {
        using var temp = new TempDirectory();
        var (pointerData, waveData) = N64SoundToolsBankTests.BuildPair(
            6, 1);
        var pointerPath = Path.Combine(temp.Path, "bank.ptr.n64");
        var wavePath = Path.Combine(temp.Path, "waves.wbk");
        var outputPath = Path.Combine(temp.Path, "symbolic-link.wav");
        File.WriteAllBytes(pointerPath, pointerData);
        File.WriteAllBytes(wavePath, waveData);
        Assert.SkipWhen(!TryCreateSymbolicLink(outputPath, pointerPath),
            "symbolic links are unavailable on this filesystem");

        Assert.Equal(1, N64AudioDecodeCommand.Execute(
            pointerPath,
            wavePath,
            0,
            32_000,
            outputPath,
            TestContext.Current.CancellationToken));

        Assert.Equal(pointerData, File.ReadAllBytes(pointerPath));
        Assert.Equal(pointerData, File.ReadAllBytes(outputPath));
        Assert.Empty(Directory.GetFiles(temp.Path, ".*.tmp"));
    }

    [Fact]
    public void Command_SymbolicLinkParentCannotAliasAndOverwritePointerSource()
    {
        using var temp = new TempDirectory();
        var realDirectory = Path.Combine(temp.Path, "real");
        var linkedDirectory = Path.Combine(temp.Path, "linked");
        Directory.CreateDirectory(realDirectory);
        Assert.SkipWhen(!TryCreateDirectorySymbolicLink(linkedDirectory, realDirectory),
            "directory symbolic links are unavailable on this filesystem");

        var (pointerData, waveData) = N64SoundToolsBankTests.BuildPair(
            6, 1);
        var pointerPath = Path.Combine(realDirectory, "bank.ptr.n64");
        var wavePath = Path.Combine(realDirectory, "waves.wbk");
        var outputPath = Path.Combine(linkedDirectory, "bank.ptr.n64");
        File.WriteAllBytes(pointerPath, pointerData);
        File.WriteAllBytes(wavePath, waveData);

        Assert.Equal(1, N64AudioDecodeCommand.Execute(
            pointerPath,
            wavePath,
            0,
            32_000,
            outputPath,
            TestContext.Current.CancellationToken));

        Assert.Equal(pointerData, File.ReadAllBytes(pointerPath));
        Assert.Equal(waveData, File.ReadAllBytes(wavePath));
        Assert.Empty(Directory.GetFiles(realDirectory, ".*.tmp"));
    }

    [Fact]
    public void Command_CaseOnlyOutputAliasIsRejectedOnCaseInsensitiveVolume()
    {
        using var temp = new TempDirectory();
        var (pointerData, waveData) = N64SoundToolsBankTests.BuildPair(
            6, 1);
        var pointerPath = Path.Combine(temp.Path, "bank.ptr.n64");
        var wavePath = Path.Combine(temp.Path, "waves.wbk");
        var outputPath = Path.Combine(temp.Path, "BANK.PTR.N64");
        File.WriteAllBytes(pointerPath, pointerData);
        File.WriteAllBytes(wavePath, waveData);
        Assert.SkipWhen(!File.Exists(outputPath),
            "the temporary filesystem is case-sensitive");

        Assert.Equal(1, N64AudioDecodeCommand.Execute(
            pointerPath,
            wavePath,
            0,
            32_000,
            outputPath,
            TestContext.Current.CancellationToken));

        Assert.Equal(pointerData, File.ReadAllBytes(pointerPath));
        Assert.Equal(waveData, File.ReadAllBytes(wavePath));
        Assert.Empty(Directory.GetFiles(temp.Path, ".*.tmp"));
    }

    [Fact]
    public void Execute_PreCancelled_PropagatesBeforeInputOrOutputAccess()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[cancelled].ptr.n64");
        var output = Path.Combine(temp.Path, "nested", "cancelled.wav");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => N64AudioDecodeCommand.Execute(
            input,
            null,
            0,
            32_000,
            output,
            cancellation.Token));

        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Command_ExplicitPair_WritesExactMonoPcm16WavAtCallerRate()
    {
        using var temp = new TempDirectory();
        var (pointerData, waveData) = N64SoundToolsBankTests.BuildPair(6, 1);
        var pointerPath = Path.Combine(temp.Path, "bank.ptr.n64");
        var wavePath = Path.Combine(temp.Path, "waves.wbk");
        var outputPath = Path.Combine(temp.Path, "nested", "wave.wav");
        File.WriteAllBytes(pointerPath, pointerData);
        File.WriteAllBytes(wavePath, waveData);

        var exitCode = N64AudioDecodeCommand.Create()
            .Parse([
                pointerPath, "--wave", wavePath, "--index", "0",
                "--sample-rate", "32000", "-o", outputPath
            ])
            .Invoke();

        Assert.Equal(0, exitCode);
        var wav = File.ReadAllBytes(outputPath);
        Assert.Equal("RIFF"u8.ToArray(), wav[..4]);
        Assert.Equal(36 + 64, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4)));
        Assert.Equal("WAVE"u8.ToArray(), wav[8..12]);
        Assert.Equal((short)1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20))); // PCM
        Assert.Equal((short)1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22))); // mono
        Assert.Equal(32_000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(64_000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28)));
        Assert.Equal((short)2, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(32)));
        Assert.Equal((short)16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34)));
        Assert.Equal("data"u8.ToArray(), wav[36..40]);
        Assert.Equal(64, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
        Assert.Equal(44 + 64, wav.Length);

        var bank = N64SoundToolsBank.Parse(pointerData, waveData);
        var wave = bank.PointerBank.Waves[0];
        var expected = N64AdpcmDecoder.Decode(
            waveData.AsSpan((int)wave.WaveBase, (int)wave.WaveLength),
            wave.Book);
        Assert.Equal(N64AdpcmDecoderTests.HashPcmLittleEndian(expected),
            Convert.ToHexString(SHA256.HashData(wav.AsSpan(44))));
    }

    [Fact]
    public void ResolveWavLoop_ConvertsOnlyProvenInfiniteAlEndExclusiveForm()
    {
        var (pointerData, _) = N64SoundToolsBankTests.BuildPair(0, 0);
        var pointer = N64SoundToolsBank.ParsePointer(pointerData);

        Assert.Null(N64AudioDecodeCommand.ResolveWavLoop(pointer.Waves[0]));
        Assert.Equal(
            new Pcm16WavLoop(0, 15, 0),
            N64AudioDecodeCommand.ResolveWavLoop(pointer.Waves[1]));
        Assert.Throws<InvalidDataException>(() =>
            N64AudioDecodeCommand.ResolveWavLoop(pointer.Waves[2]));
    }

    private static bool TryCreateHardLink(string linkPath, string targetPath)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? CreateHardLinkWindows(linkPath, targetPath, IntPtr.Zero)
                : CreateHardLinkUnix(targetPath, linkPath) == 0;
        }
        catch (Exception exception) when (exception is IOException or
                                              UnauthorizedAccessException or
                                              NotSupportedException or
                                              DllNotFoundException or
                                              EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool TryCreateSymbolicLink(string linkPath, string targetPath)
    {
        try
        {
            _ = File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or
                                              UnauthorizedAccessException or
                                              NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryCreateDirectorySymbolicLink(string linkPath, string targetPath)
    {
        try
        {
            _ = Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or
                                              UnauthorizedAccessException or
                                              NotSupportedException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateHardLinkW",
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkWindows(
        string fileName,
        string existingFileName,
        IntPtr securityAttributes);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA2101",
        Justification = "POSIX link requires UTF-8 paths; both arguments explicitly marshal as lossless LPUTF8Str.")]
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int CreateHardLinkUnix(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string existingPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

    [CorpusFact]
    public void Command_Thps3RomAndExplicitPair_AreByteIdenticalRuntimeGolden()
    {
        const string build = "Tony Hawk's Pro Skater 3 (2002-8-20, N64 - Final)";
        const string romName = "Tony Hawk's Pro Skater 3 (USA).z64";
        var romPath = paths.FindSampleFile(build, romName);
        Assert.SkipWhen(romPath == null, "THPS3 N64 ROM sample not available");
        var sources = N64AudioInspectCommand.ResolveSources(romPath, null);

        using var temp = new TempDirectory();
        var pointerPath = Path.Combine(temp.Path, sources.PointerSource);
        var wavePath = Path.Combine(temp.Path, sources.WaveSource);
        var romOutput = Path.Combine(temp.Path, "rom.wav");
        var pairOutput = Path.Combine(temp.Path, "pair.wav");
        File.WriteAllBytes(pointerPath, sources.PointerData);
        File.WriteAllBytes(wavePath, sources.WaveData);

        Assert.Equal(0, N64AudioDecodeCommand.Execute(
            romPath, null, 221, 32_000, romOutput, TestContext.Current.CancellationToken));
        Assert.Equal(0, N64AudioDecodeCommand.Execute(
            pointerPath, wavePath, 221, 32_000, pairOutput, TestContext.Current.CancellationToken));

        var romWav = File.ReadAllBytes(romOutput);
        Assert.Equal(romWav, File.ReadAllBytes(pairOutput));
        Assert.Equal(640, BinaryPrimitives.ReadInt32LittleEndian(romWav.AsSpan(40)));
        Assert.Equal(
            "FB5D1A6718250BF978FC3C63B354199EE065437D8A46B0EB22C6D4F031D23E16",
            Convert.ToHexString(SHA256.HashData(romWav.AsSpan(44))));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "nmt-n64-audio-decode-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}