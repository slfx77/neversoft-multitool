using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SmafAudioTests(TestPaths paths)
{
    [CorpusFact]
    public void SupportedScoresProbeOriginalDurationAndMalformedScoresDoNot()
    {
        var raw = SmafCorpusTests.ReadOriginal(paths, 72);
        var info = MobileAudioFormatSupport.Probe(raw);
        Assert.NotNull(info);
        Assert.Equal("SMAF", info.Format);
        Assert.Equal(2.932, info.DurationSeconds);
        Assert.Equal(2.932, AudioDurationProbe.Probe("SMAF", raw));
        Assert.Contains("portable FM", info.RecoveryNote);
        Assert.True(MobileAudioFormatSupport.NeedsContentProbe("SOUND.MMF"));
        Assert.True(MobileAudioFormatSupport.NeedsContentProbe("sound.smaf"));
        Assert.Null(MobileAudioFormatSupport.Probe(raw.AsSpan(0, raw.Length - 1)));
        using var temp = new Scratch();
        var file = Path.Combine(temp.Path, "sound.mmf");
        File.WriteAllBytes(file, raw);
        Assert.Equal(FormatProbe.FormatSupport.Supported, FormatProbe.ProbeAudio(file).Support);
        raw[20] ^= 1;
        File.WriteAllBytes(file, raw);
        Assert.Equal(FormatProbe.FormatSupport.Unsupported, FormatProbe.ProbeAudio(file).Support);
        var output = Path.Combine(temp.Path, "out");
        Assert.False(SmafAudio.ConvertToWav(new FileSystemAssetSource(file), "sound", output).Success);
        Assert.Throws<OperationCanceledException>(() =>
            SmafAudio.ConvertToWav(new FileSystemAssetSource(file), "sound", output, new CancellationToken(true)));
        Assert.False(Directory.Exists(output));
    }

    [CorpusTheory]
    [InlineData(".wav")]
    [InlineData(".json")]
    public void EitherDestinationMatchingAnOriginalRejectsBothOutputsBeforeRendering(string extension)
    {
        using var temp = new Scratch();
        var file = Path.Combine(temp.Path, "sound.mmf");
        File.WriteAllBytes(file, SmafCorpusTests.ReadOriginal(paths, 72));
        var original = Path.Combine(temp.Path, "original.bin");
        File.WriteAllBytes(original, [1, 5, 9]);
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(output);
        var collision = Path.Combine(output, "sound" + extension);
        File.Copy(original, collision);
        var result = SmafAudio.ConvertToWav(new FileSystemAssetSource(file), "sound", output);
        Assert.False(result.Success);
        Assert.Contains("protected source", result.ErrorMessage);
        Assert.Equal(collision, Assert.Single(Directory.GetFiles(output)));
        Assert.Equal(new byte[] { 1, 5, 9 }, File.ReadAllBytes(collision));
    }

    [CorpusFact]
    public void LastSmafManifestCollisionRejectsBatchBeforeAnyEarlierAudioIsWritten()
    {
        using var temp = new Scratch();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(input, "first.vag"), new byte[16]);
        File.WriteAllBytes(Path.Combine(input, "last.mmf"), SmafCorpusTests.ReadOriginal(paths, 72));
        File.WriteAllBytes(Path.Combine(input, "original.bin"), [1, 5, 9]);
        File.Copy(Path.Combine(input, "original.bin"), Path.Combine(output, "last.json"));
        Assert.Equal(1, AudioCommand.Execute(input, output, false, 0));
        Assert.Equal("last.json", Path.GetFileName(Assert.Single(Directory.GetFiles(output))));
    }

    [CorpusFact]
    public void ArchiveOriginalIsProtectedAndDeclaredOversizedEntryDoesNotReadPayload()
    {
        using var temp = new Scratch();
        var jar = Path.Combine(temp.Path, "music.jar");
        WriteJar(jar, SmafCorpusTests.ReadOriginal(paths, 72));
        var backend = ArchiveAssetBackend.TryOpen(jar);
        Assert.NotNull(backend);
        using (backend.FileSystem)
        {
            var source = new ArchiveAssetSource(backend,
                Assert.Single(backend.Entries, entry => entry.FullName == "sound.mmf"));
            var output = Path.Combine(temp.Path, "out");
            Directory.CreateDirectory(output);
            File.Copy(jar, Path.Combine(output, "sound.json"));
            Assert.Contains("protected source", SmafAudio.ConvertToWav(source, "sound", output).ErrorMessage);
            Assert.Single(Directory.GetFiles(output));
            source.Entry.Size = SmafFile.MaximumBytes + 1L;
            Assert.Contains("one MiB", SmafAudio.ConvertToWav(source, "sound", output).ErrorMessage);
        }
    }

    [CorpusFact]
    public void DedicatedRepeatedBatchAndArchiveExportsMatchReferencePcmAndRetainOriginalScore()
    {
        using var temp = new Scratch();
        var raw = SmafCorpusTests.ReadOriginal(paths, 72);
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobileSmafAudio.json")));
        var expected = golden.RootElement.GetProperty("renders").EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == "resource-72");
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        var file = Path.Combine(input, "sound.mmf");
        File.WriteAllBytes(file, raw);
        var output = Path.Combine(temp.Path, "dedicated");
        Assert.Equal(0, SmafRenderCommand.Execute(file, output));
        Verify(output);
        Assert.Equal(0, SmafRenderCommand.Execute(file, output));
        Verify(output);
        output = Path.Combine(temp.Path, "batch");
        Assert.Equal(0, AudioCommand.Execute(input, output, false, 0));
        Verify(output);
        var jar = Path.Combine(temp.Path, "music.jar");
        WriteJar(jar, raw);
        var jarHash = Hash(File.ReadAllBytes(jar));
        var backend = ArchiveAssetBackend.TryOpen(jar);
        Assert.NotNull(backend);
        using (backend.FileSystem)
        {
            output = Path.Combine(temp.Path, "archived");
            var source = new ArchiveAssetSource(backend,
                Assert.Single(backend.Entries, entry => entry.FullName == "sound.mmf"));
            var result = SmafAudio.ConvertToWav(source, "sound", output);
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Contains("portable FM", result.Notice);
            Verify(output);
        }

        Assert.Equal(jarHash, Hash(File.ReadAllBytes(jar)));
        Assert.Equal(raw, File.ReadAllBytes(file));

        void Verify(string directory)
        {
            Assert.Equal(2, Directory.GetFiles(directory).Length);
            var wav = File.ReadAllBytes(Path.Combine(directory, "sound.wav"));
            Assert.Equal(expected.GetProperty("frames").GetInt64() * 4 + 44, wav.Length);
            Assert.Equal(expected.GetProperty("pcmSha256").GetString(), Hash(wav.AsSpan(44)));
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "sound.json")));
            var root = json.RootElement;
            Assert.Equal(raw, root.GetProperty("originalSmaf").GetBytesFromBase64());
            Assert.Equal(Hash(raw), root.GetProperty("sourceSha256").GetString());
            Assert.Equal(Hash(raw), root.GetProperty("score").GetProperty("sha256").GetString());
            var render = root.GetProperty("render");
            Assert.Equal(expected.GetProperty("pcmSha256").GetString(), render.GetProperty("pcmSha256").GetString());
            Assert.Equal(expected.GetProperty("releaseFrames").GetInt64(),
                render.GetProperty("releaseFrames").GetInt64());
            Assert.True(render.GetProperty("extendedPitches").GetArrayLength() > 0);
            Assert.True(render.GetProperty("timeline").GetProperty("commands").GetArrayLength() > 0);
            Assert.Contains("not chip-exact", root.GetProperty("policy").GetString());
            Assert.Equal(16, root.GetProperty("attackSamples").GetArrayLength());
            Assert.Equal(16, root.GetProperty("decaySamples").GetArrayLength());
            Assert.Equal(16, root.GetProperty("releaseSamples").GetArrayLength());
        }
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void WriteJar(string path, byte[] bytes)
    {
        using var jar = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var manifest = jar.CreateEntry("META-INF/MANIFEST.MF").Open())
        {
            manifest.Write("Manifest-Version: 1.0\r\n\r\n"u8);
        }

        using var entry = jar.CreateEntry("sound.mmf").Open();
        entry.Write(bytes);
    }

    private sealed class Scratch : IDisposable
    {
        private readonly string _name = "nmt-smaf-test-" + Guid.NewGuid().ToString("N");

        private readonly string _root = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath())
            .TrimEnd(System.IO.Path.DirectorySeparatorChar);

        public Scratch()
        {
            Path = System.IO.Path.Combine(_root, _name);
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            DeleteOwnedDirectory();
        }

        private void DeleteOwnedDirectory()
        {
            var full = System.IO.Path.GetFullPath(Path);
            if (System.IO.Path.GetDirectoryName(full) != _root || System.IO.Path.GetFileName(full) != _name)
            {
                throw new InvalidOperationException("Scratch directory escaped its original parent.");
            }

            Directory.Delete(full, true);
        }
    }
}