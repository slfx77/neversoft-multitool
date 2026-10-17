using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class MidiAudioTests(TestPaths paths)
{
    /// <summary>The registered operation preserves nullable format-2 selection and validates the selected timeline before loading a native library.</summary>
    /// <param name="sequenceIndex">No selection, the ordinary timeline, the SysEx timeline or an invalid index.</param>
    /// <returns>Completion after distinct selection results, protected outputs and borrowed source ownership are checked.</returns>
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RegisteredFormatTwoPreservesExactSequenceSelectionBeforeNativeLoading(int? sequenceIndex)
    {
        var token = TestContext.Current.CancellationToken;
        var raw = StandardMidiFileTests.File(2, 480,
            Convert.FromHexString("8360FF2F00"), Convert.FromHexString("00F00201F700FF2F00"));
        var originalHash = Hash(raw);
        using var temp = new TempDirectory();
        using var source = new AudioConversionTestSource("original.mid", raw);
        var original = Path.Combine(temp.Path, "original.bin");
        byte[] protectedBytes = [11, 22, 33];
        await File.WriteAllBytesAsync(original, protectedBytes, token);
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(output);
        var collision = Path.Combine(output, "planned.json");
        await File.WriteAllBytesAsync(collision, protectedBytes, token);
        var options = new MidiRenderOptions(Path.Combine(temp.Path, "missing.dll"), Path.Combine(temp.Path, "missing.sf2"));
        var request = new AudioConversionRequest(source, source.EntryName, "MIDI", output, "planned", MidiOptions: options)
        {
            MidiSequenceIndex = sequenceIndex
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.midi", request, token);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        if (sequenceIndex is null)
        {
            Assert.Equal("Format-2 MIDI requires an explicit independent sequence index.", result.ErrorMessage);
        }
        else if (sequenceIndex == 0)
        {
            Assert.Contains("protected source", result.ErrorMessage);
        }
        else if (sequenceIndex == 1)
        {
            Assert.Equal("This MIDI audition route does not interpret SysEx payloads.", result.ErrorMessage);
        }
        else
        {
            Assert.Contains("sequenceIndex", result.ErrorMessage);
        }
        Assert.Equal(protectedBytes, await File.ReadAllBytesAsync(collision, token));
        Assert.Equal(collision, Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories)));
        Assert.Equal(originalHash, Hash(raw));
        Assert.Equal(1, source.Reads);
        Assert.Empty(source.CompanionNames);
        Assert.False(source.Disposed);
    }

    /// <summary>Registered and dedicated MIDI conversion preserve cancellation before source or native dependency access.</summary>
    /// <returns>Completion after the original token, borrowed source and unopened destination are checked.</returns>
    [Fact]
    public async Task RegisteredAndDedicatedPreCancellationPreventScoreAndDependencyAccess()
    {
        using var temp = new TempDirectory();
        using var source = new AudioConversionTestSource("unopened.mid", []);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var output = Path.Combine(temp.Path, "not-created");
        var library = Path.Combine(temp.Path, "missing.dll");
        var font = Path.Combine(temp.Path, "missing.sf2");
        var request = new AudioConversionRequest(source, source.EntryName, "MIDI", output, "planned",
            MidiOptions: new MidiRenderOptions(library, font)) { MidiSequenceIndex = 1 };

        var registered = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert.midi", request, cancellation.Token));
        var dedicated = Assert.ThrowsAny<OperationCanceledException>(() =>
            MidiRenderCommand.Execute(Path.Combine(temp.Path, "missing.mid"), output, library, font, 1, cancellation.Token));

        Assert.Equal(cancellation.Token, registered.CancellationToken);
        Assert.Equal(cancellation.Token, dedicated.CancellationToken);
        Assert.Equal(0, source.Reads);
        Assert.Empty(source.CompanionNames);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    private static byte[] EmptyMidi()
    {
        return StandardMidiFileTests.File(0, 480, Convert.FromHexString("00FF2F00"));
    }

    [Fact]
    public void RecognizesMidiAndReportsSourceDurationWithoutInventingInstrumentRelease()
    {
        var data = StandardMidiFileTests.File(0, 480, Convert.FromHexString("8360FF2F00"));
        var info = MobileAudioFormatSupport.Probe(data);
        Assert.NotNull(info);
        Assert.Equal("MIDI", info.Format);
        Assert.Equal(0.5, info.DurationSeconds);
        Assert.Contains("excludes instrument releases", info.RecoveryNote);
        Assert.True(MobileAudioFormatSupport.NeedsContentProbe("Music.MIDI"));
        Assert.Null(MobileAudioFormatSupport.Probe(data.AsSpan(0, data.Length - 1)));
        Assert.Null(
            MobileAudioFormatSupport.Probe(StandardMidiFileTests.File(2, 480, Convert.FromHexString("00FF2F00"))));
    }

    [Fact]
    public void MalformedMissingConfigurationAndCancellationCreateNoOutputs()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "song.mid");
        var output = Path.Combine(temp.Path, "out");
        File.WriteAllBytes(input, "MThd"u8.ToArray());
        var source = new FileSystemAssetSource(input);
        Assert.False(
            MidiAudio.ConvertToWav(source, "song", output, new MidiRenderOptions("missing", "missing"), token: TestContext.Current.CancellationToken).Success);
        File.WriteAllBytes(input, EmptyMidi());
        var unconfigured = MidiAudio.ConvertToWav(source, "song", output, new MidiRenderOptions(null, null), token: TestContext.Current.CancellationToken);
        Assert.Contains("Select a FluidSynth", unconfigured.ErrorMessage);
        Assert.Throws<OperationCanceledException>(() => MidiAudio.ConvertToWav(source, "song", output,
            new MidiRenderOptions("missing", "missing"), token: new CancellationToken(true)));
        Assert.False(Directory.Exists(output));
        Assert.Equal(EmptyMidi(), File.ReadAllBytes(input));
    }

    [Theory]
    [InlineData(".wav")]
    [InlineData(".json")]
    public void EitherOutputAliasingAnAdjacentOriginalRejectsTheWholePlanBeforeLibraryLoading(string extension)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "song.mid");
        File.WriteAllBytes(input, EmptyMidi());
        var original = Path.Combine(temp.Path, "other.bin");
        File.WriteAllBytes(original, [11, 22, 33]);
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(output);
        var collision = Path.Combine(output, "song" + extension);
        File.Copy(original, collision);
        var result = MidiAudio.ConvertToWav(new FileSystemAssetSource(input), "song", output, new MidiRenderOptions(Path.Combine(temp.Path, "missing.dll"), Path.Combine(temp.Path, "missing.sf2")), token: TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Contains("protected source", result.ErrorMessage);
        Assert.Equal(collision, Assert.Single(Directory.GetFiles(output)));
        Assert.Equal(new byte[] { 11, 22, 33 }, File.ReadAllBytes(collision));
        Assert.Equal(EmptyMidi(), File.ReadAllBytes(input));
    }

    [Fact]
    public void BatchChecksTheLastMidiManifestBeforeWritingOtherAudio()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(input, "first.vag"), new byte[16]);
        File.WriteAllBytes(Path.Combine(input, "last.mid"), EmptyMidi());
        File.WriteAllBytes(Path.Combine(input, "original.bin"), [12, 23, 34]);
        File.Copy(Path.Combine(input, "original.bin"), Path.Combine(output, "last.json"));
        Assert.Equal(1,
            AudioCommand.Execute(input, output, false, 0,
                midiOptions: new MidiRenderOptions("missing.dll", "missing.sf2"), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("last.json", Path.GetFileName(Assert.Single(Directory.GetFiles(output))));
    }

    [Fact]
    public void ArchiveCarrierIsProtectedAndDeclaredOversizedMidiDoesNotReadPayload()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "music.jar");
        WriteJar(path, "song.mid", EmptyMidi());
        var backend = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(backend);
        using (backend.FileSystem)
        {
            var source = new ArchiveAssetSource(backend,
                Assert.Single(backend.Entries, entry => entry.FullName == "song.mid"));
            var output = Path.Combine(temp.Path, "out");
            Directory.CreateDirectory(output);
            File.Copy(path, Path.Combine(output, "song.json"));
            var result = MidiAudio.ConvertToWav(source, "song", output, new MidiRenderOptions("missing.dll", "missing.sf2"), token: TestContext.Current.CancellationToken);
            Assert.Contains("protected source", result.ErrorMessage);
            Assert.Single(Directory.GetFiles(output));
            source.Entry.Size = StandardMidiFile.MaximumBytes + 1L;
            result = MidiAudio.ConvertToWav(source, "song", output, new MidiRenderOptions("missing.dll", "missing.sf2"), token: TestContext.Current.CancellationToken);
            Assert.Contains("four MiB", result.ErrorMessage);
        }
    }

    [CorpusFact]
    public void CommandsAndArchiveAdapterMatchActualReferencePcmAndRetainCompleteSourceMetadata()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Imported mobile corpus unavailable.");
        var builds = paths.SampleBuildsDir!;
        var repo = Path.GetFullPath(Path.Combine(builds, "..", ".."));
        var tools = Path.Combine(repo, "output", "research-tools", "mobile-midi");
        var library = Path.Combine(tools, "fluidsynth", "fluidsynth-v2.6.0-win10-x64-cpp11", "bin",
            "libfluidsynth-3.dll");
        var font = Path.Combine(tools, "GeneralUser-GS.sf2");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || !File.Exists(library) || !File.Exists(font),
            "Isolated FluidSynth reference unavailable.");
        using var reference =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "MobileMidiAudio.json")));
        using var events = JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "MobileMidi.json")));
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(builds, "mobile-catalog.json")));
        var variants = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(v => v.GetProperty("status").GetString() == "imported")
            .ToDictionary(v => v.GetProperty("sha256").GetString()!, v => v.GetProperty("outputPath").GetString()!);
        var expected = reference.RootElement.GetProperty("streams").EnumerateArray()
            .Single(v =>
                v.GetProperty("sourceSha256").GetString()!.StartsWith("637df0779a6f", StringComparison.Ordinal));
        var digest = expected.GetProperty("sourceSha256").GetString()!;
        var sourceInfo = events.RootElement.EnumerateArray().Single(v => v.GetProperty("sha256").GetString() == digest);
        var raw = FluidSynthMidiCorpusTests.ReadOriginal(builds, variants, sourceInfo);
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        var path = Path.Combine(input, "song.mid");
        File.WriteAllBytes(path, raw);
        var dedicated = Path.Combine(temp.Path, "dedicated");
        Assert.Equal(0, MidiRenderCommand.Execute(path, dedicated, library, font));
        Verify(dedicated);
        // Repeated exports can replace their own generated files in a separate directory.
        Assert.Equal(0, MidiRenderCommand.Execute(path, dedicated, library, font));
        Verify(dedicated);
        var batch = Path.Combine(temp.Path, "batch");
        Assert.Equal(0, AudioCommand.Execute(input, batch, true, 0, midiOptions: new MidiRenderOptions(library, font)));
        Verify(batch);
        var jarPath = Path.Combine(temp.Path, "music.jar");
        WriteJar(jarPath, "sound/song.mid", raw);
        var carrierHash = Hash(File.ReadAllBytes(jarPath));
        var backend = ArchiveAssetBackend.TryOpen(jarPath);
        Assert.NotNull(backend);
        using (backend.FileSystem)
        {
            var archived = Path.Combine(temp.Path, "archived");
            var result = MidiAudio.ConvertToWav(
                new ArchiveAssetSource(backend,
                    Assert.Single(backend.Entries, entry => entry.FullName == "sound/song.mid")),
                "song", archived, new MidiRenderOptions(library, font));
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Contains("2 preset substitution", result.Notice);
            Verify(archived);
        }

        Assert.Equal(carrierHash, Hash(File.ReadAllBytes(jarPath)));
        Assert.Equal(raw, File.ReadAllBytes(path));

        void Verify(string output)
        {
            Assert.Equal(2, Directory.GetFiles(output).Length);
            var wave = File.ReadAllBytes(Path.Combine(output, "song.wav"));
            Assert.Equal(expected.GetProperty("frames").GetInt32() * 4 + 44, wave.Length);
            Assert.Equal(expected.GetProperty("pcmSha256").GetString(), Hash(wave.AsSpan(44)));
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "song.json")));
            var root = json.RootElement;
            Assert.Equal(digest, root.GetProperty("sourceSha256").GetString());
            Assert.Equal(expected.GetProperty("pcmSha256").GetString(), root.GetProperty("pcmSha256").GetString());
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.GetProperty("presetSelections").GetRawText()),
                JsonNode.Parse(root.GetProperty("render").GetProperty("presetSelections").GetRawText())));
            var parsed = StandardMidiFile.Parse(raw);
            var tracks = root.GetProperty("midi").GetProperty("tracks");
            Assert.Equal(parsed.Tracks.Count, tracks.GetArrayLength());
            foreach (var track in parsed.Tracks)
            {
                var items = tracks[track.Index].GetProperty("events");
                Assert.Equal(track.Events.Count, items.GetArrayLength());
                foreach (var item in track.Events)
                {
                    var actual = items[item.Order];
                    Assert.Equal(item.Payload, actual.GetProperty("payload").GetBytesFromBase64());
                    Assert.Equal(item.Status, actual.GetProperty("status").GetInt32());
                    Assert.Equal(item.Offset, actual.GetProperty("offset").GetInt32());
                    Assert.Equal(item.EncodedLength, actual.GetProperty("encodedLength").GetInt32());
                    Assert.Equal(item.Tick, actual.GetProperty("tick").GetInt64());
                    Assert.Equal(item.RunningStatus, actual.GetProperty("runningStatus").GetBoolean());
                    Assert.Equal(item.Seconds.Numerator,
                        actual.GetProperty("seconds").GetProperty("numerator").GetInt64());
                    Assert.Equal(item.Seconds.Denominator,
                        actual.GetProperty("seconds").GetProperty("denominator").GetInt64());
                }
            }
        }
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    private static void WriteJar(string path, string name, byte[] bytes)
    {
        using var jar = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var manifest = jar.CreateEntry("META-INF/MANIFEST.MF").Open())
        {
            manifest.Write("Manifest-Version: 1.0\r\n\r\n"u8);
        }

        using var entry = jar.CreateEntry(name).Open();
        entry.Write(bytes);
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly string _name = "nmt-midi-tests-" + Guid.NewGuid().ToString("N");
        private readonly string _root = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath());

        public TempDirectory()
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
            if (System.IO.Path.GetDirectoryName(full) != _root.TrimEnd(System.IO.Path.DirectorySeparatorChar)
                || System.IO.Path.GetFileName(full) != _name)
            {
                throw new InvalidOperationException("Scratch cleanup escaped its original directory.");
            }

            Directory.Delete(full, true);
        }
    }
}
