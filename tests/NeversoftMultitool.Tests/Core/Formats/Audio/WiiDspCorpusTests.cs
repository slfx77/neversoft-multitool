using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Real one-pass DSP PCM verification, including PG's explicit language-indexed WAD ranges.
///     This does not prove automatic archive discovery, loop playback, or native Wii mixing.
/// </summary>
public sealed class WiiDspCorpusTests(TestPaths paths, ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private const string DhjBuild = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";

    private const string PgBuild = "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)";

    // r2117's standard recognizer rejects all-zero coefficient tables, including authored
    // silence. Its generic DSP codec still decodes them correctly from unchanged source bytes.
    private const string ZeroCoefficientDspTxth = """
                                                  codec = NGC_DSP
                                                  channels = 1
                                                  sample_rate = @0x08:BE
                                                  start_offset = 0x60
                                                  sample_type = samples
                                                  num_samples = @0x00:BE
                                                  coef_offset = 0x1C
                                                  coef_endianness = BE
                                                  hist_offset = 0x40
                                                  hist_endianness = BE
                                                  loop_flag = 0
                                                  """;

    private static readonly (string Name, int Entries, string Sha256)[] PgIndexes =
    [
        ("streamsne.hed", 1365, "D15723F254DD7637EE0E89E805890F395A240632F67EEBF9AC7C31F6DF6E4472"),
        ("streamsnf.hed", 1352, "89C50B71EFE202C1C6C1B621C49CF17F0C49CCC27698001D7395AD5890A398BC"),
        ("streamsng.hed", 1352, "E12A6519289FCF3680DE65771753B7FF717853682F87AED2DE58B22E0073F4B4"),
        ("streamsni.hed", 1365, "D15723F254DD7637EE0E89E805890F395A240632F67EEBF9AC7C31F6DF6E4472"),
        ("streamsns.hed", 1357, "AA5A347102DED6D4217C10B7E7300451CF6B3EBCC1ED044A5574D03226A0E27C")
    ];

    [CorpusFact]
    public void Convert_AutomaticallyDiscoveredPgWad_PinsDecodedCorpus()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var wadPath = Path.Combine(paths.SampleBuildsDir!, PgBuild, "streams", "streamsn.wad");
        Assert.True(File.Exists(wadPath), "Missing real PG streamsn.wad fixture");
        var before = HashFile(wadPath);
        var backend = ArchiveAssetBackend.TryOpen(wadPath);
        Assert.NotNull(backend);
        using var archiveLifetime = backend.FileSystem;
        Assert.Equal(4706, backend.Entries.Count);
        Assert.Equal(6791, backend.Entries.Sum(static entry => entry.WadIndexNames.Count));
        using var scratch = new CompressedAudioCancellationDirectory();
        using var pg = new FamilySummary("PG automatically discovered archive sources");
        var token = TestContext.Current.CancellationToken;
        foreach (var entry in backend.Entries.OrderBy(static entry => entry.Offset).ThenBy(static entry => entry.Size))
        {
            token.ThrowIfCancellationRequested();
            var asset = new ArchiveAssetSource(backend, entry);
            var data = asset.ReadBytes();
            ValidateIndependentProfile(data, asset.DisplayName);
            var source = new DspSource("PG", $"PG:streams/streamsn.wad@{entry.Offset:X}+{entry.Size}",
                wadPath, entry.Offset, checked((int)entry.Size));
            var wavePath = Path.Combine(scratch.Path, "converted.wav");
            Assert.False(File.Exists(wavePath));
            var result = WiiDspAudio.ConvertToWav(asset, "converted", scratch.Path, token);
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, result.SamplesWritten);
            var pcm = ReadStrictPcm(wavePath, data, source.Identity);
            pg.Add(source, data, pcm);
            Assert.Equal(Hash(data), Hash(source.Read()));
            File.Delete(wavePath);
            if (pg.Count % 512 == 0)
            {
                output.WriteLine($"Verified {pg.Count}/4706 automatically discovered archive PCM streams.");
            }
        }

        pg.AssertPinned(4706, 146342208, 255308256, 3, 20,
            "377979C1D0CF141648D6BEA546D564BB9109F696C613306CA2EB7F682EE17A91",
            "F08698B039EAACFC317754F4D8C083563358F9AE3BB4C7D53EAA4DCAAA1E9622");
        Assert.Equal(before, HashFile(wadPath));
        foreach (var (name, _, expectedHash) in PgIndexes)
        {
            Assert.Equal(expectedHash, HashFile(Path.Combine(Path.GetDirectoryName(wadPath)!, name)));
        }

        output.WriteLine(JsonSerializer.Serialize(pg.Snapshot()));

        static string HashFile(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
    }

    [CorpusFact]
    public async Task Convert_AllLooseAndIndexedWiiStreams_MatchesPinnedVgmstreamExactly()
    {
        var executable = WiiDspExternalOracle.RequireExecutable();
        var sources = EnumerateSources();
        using var scratch = new CompressedAudioCancellationDirectory();
        using var dhj = new FamilySummary("DHJ loose");
        using var pg = new FamilySummary("PG distinct indexed WAD ranges");
        var token = TestContext.Current.CancellationToken;

        foreach (var batch in sources.Chunk(32))
        {
            token.ThrowIfCancellationRequested();
            var oracleInputs = new List<string>();
            foreach (var source in batch)
            {
                var data = source.Read();
                // The old r2117 native decoder must never receive an invalid predictor.
                ValidateIndependentProfile(data, source.Identity);
                Assert.NotNull(WiiDspAudio.Probe(data));
                var directory = Path.Combine(scratch.Path, oracleInputs.Count.ToString("D2"));
                Directory.CreateDirectory(directory);
                var input = Path.Combine(directory, "input.dsp");
                Assert.False(File.Exists(input + ".txth"), "An oracle sidecar must not survive its batch.");
                await File.WriteAllBytesAsync(input, data, TestContext.Current.CancellationToken);
                if (HasZeroCoefficients(data))
                {
                    await File.WriteAllTextAsync(input + ".txth", ZeroCoefficientDspTxth, new UTF8Encoding(false), TestContext.Current.CancellationToken);
                    output.WriteLine($"Raw DSP via TXTH for zero coefficient table: {source.Identity}");
                }

                oracleInputs.Add(input);
            }

            await WiiDspExternalOracle.DecodeBatchAsync(executable, oracleInputs, token);
            for (var index = 0; index < batch.Length; index++)
            {
                var source = batch[index];
                var data = await File.ReadAllBytesAsync(oracleInputs[index], TestContext.Current.CancellationToken);
                var oraclePath = oracleInputs[index] + ".wav";
                var oraclePcm = ReadStrictPcm(oraclePath, data, source.Identity);
                var producedPath = ConvertAndRead(data, Path.GetDirectoryName(oraclePath)!);
                var actualPcm = ReadStrictPcm(producedPath, data, source.Identity);
                Assert.True(actualPcm.AsSpan().SequenceEqual(oraclePcm),
                    $"PCM mismatch: {source.Identity}; expected {Hash(oraclePcm)}, actual {Hash(actualPcm)}");
                (source.Family == "DHJ" ? dhj : pg).Add(source, data, actualPcm);
                Assert.Equal(Hash(data), Hash(source.Read()));
                // Only these exact generated children are deleted; bounded batches never retain the full PCM corpus.
                File.Delete(producedPath);
                File.Delete(oraclePath);
                File.Delete(oracleInputs[index] + ".txth");
                File.Delete(oracleInputs[index]);
            }

            output.WriteLine($"Compared {dhj.Count + pg.Count}/{sources.Count} complete one-pass PCM streams.");
        }

        WriteSummary(dhj, pg);
    }

    [CorpusFact]
    public void Convert_AllLooseAndIndexedWiiStreams_PinsDecodedCorpus()
    {
        var sources = EnumerateSources();
        using var scratch = new CompressedAudioCancellationDirectory();
        using var dhj = new FamilySummary("DHJ loose");
        using var pg = new FamilySummary("PG distinct indexed WAD ranges");
        foreach (var source in sources)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var data = source.Read();
            ValidateIndependentProfile(data, source.Identity);
            // Exercise the actual physical streaming route for every loose DHJ file;
            // PG's explicitly indexed ranges still enter through the shared byte adapter.
            var wavePath = ConvertAndRead(data, scratch.Path, source.Family == "DHJ" ? source.FilePath : null);
            var pcm = ReadStrictPcm(wavePath, data, source.Identity);
            (source.Family == "DHJ" ? dhj : pg).Add(source, data, pcm);
            Assert.Equal(Hash(data), Hash(source.Read()));
            File.Delete(wavePath);
            if ((dhj.Count + pg.Count) % 512 == 0)
            {
                output.WriteLine($"Verified {dhj.Count + pg.Count}/{sources.Count} frozen PCM sources.");
            }
        }

        WriteSummary(dhj, pg);
    }

    private static string ConvertAndRead(byte[] data, string directory, string? physicalPath = null)
    {
        var destination = Path.Combine(directory, "converted.wav");
        Assert.False(File.Exists(destination), "A corpus conversion must not reuse a previous PCM output.");
        var originalHash = Hash(data);
        var token = TestContext.Current.CancellationToken;
        var result = physicalPath == null
            ? HandheldAudioFormatSupport.ConvertToWav("DSP", data, "converted", directory, token)
            : WiiDspAudio.ConvertToWav(physicalPath, "converted", directory, token);
        Assert.NotNull(result);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(originalHash, Hash(data));
        return destination;
    }

    private void WriteSummary(FamilySummary dhj, FamilySummary pg)
    {
        // Frozen only after every PCM sample matched the pinned external decoder.
        // Each digest hashes UTF-8 identity + NUL + uppercase per-file SHA256 + LF.
        // Loose identities sort normalized relative paths; PG ranges sort numeric offset/length.
        dhj.AssertPinned(6578, 124295712, 216412392, 1, 0,
            "80FF4FCB24972553747C08B7DFFA4E87D05EEA5401C55A938DBDA884F3E84AF5",
            "62E142A2D90898E0CB19D768B9A83BE978ED0457C7C2F247EA1D722034F04FFF");
        pg.AssertPinned(4706, 146342208, 255308256, 3, 20,
            "377979C1D0CF141648D6BEA546D564BB9109F696C613306CA2EB7F682EE17A91",
            "F08698B039EAACFC317754F4D8C083563358F9AE3BB4C7D53EAA4DCAAA1E9622");
        output.WriteLine(JsonSerializer.Serialize(new[] { dhj.Snapshot(), pg.Snapshot() },
            JsonOptions));
    }

    private List<DspSource> EnumerateSources()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var result = new List<DspSource>();
        foreach (var (family, build) in new[] { ("DHJ", DhjBuild), ("PG", PgBuild) })
        {
            var root = Path.Combine(paths.SampleBuildsDir!, build);
            Assert.True(Directory.Exists(root), $"Missing build: {build}");
            var extensionless = 0;
            var accepted = 0;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                         .Where(static file => Path.GetExtension(file).Length == 0)
                         .OrderBy(file => Path.GetRelativePath(root, file).Replace('\\', '/'), StringComparer.Ordinal))
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                extensionless++;
                using var stream = File.OpenRead(file);
                var header = new byte[WiiDspAudio.HeaderSize];
                if (stream.Length < header.Length)
                {
                    continue;
                }

                stream.ReadExactly(header);
                // Independent header-only candidate selection: never filter through the decoder being tested.
                if (!HasProfile(header, stream.Length))
                {
                    continue;
                }

                var identity = family + ":" + Path.GetRelativePath(root, file).Replace('\\', '/');
                result.Add(new DspSource(family, identity, file, 0, checked((int)stream.Length)));
                accepted++;
            }

            output.WriteLine($"{family}: {extensionless} loose extensionless candidates, {accepted} DSP headers.");
            Assert.Equal(family == "DHJ" ? 6790 : 0, extensionless);
            Assert.Equal(family == "DHJ" ? 6578 : 0, accepted);
            if (family == "DHJ")
            {
                WiiDspDhjIndexProof.AssertMatches(root, result.Where(static source => source.Family == "DHJ")
                    .ToDictionary(source => Path.GetRelativePath(root, source.FilePath).Replace('\\', '/'),
                        static source => source.Length, StringComparer.Ordinal), output);
            }
        }

        var pgStreams = Path.Combine(paths.SampleBuildsDir!, PgBuild, "streams");
        var wadPath = Path.Combine(pgStreams, "streamsn.wad");
        Assert.True(File.Exists(wadPath));
        var wadLength = new FileInfo(wadPath).Length;
        var ranges = new Dictionary<(long Offset, int Length), DspSource>();
        foreach (var (name, expectedEntries, expectedSha256) in PgIndexes)
        {
            var hedPath = Path.Combine(pgStreams, name);
            Assert.True(File.Exists(hedPath), $"Missing explicit PG language index: {name}");
            var hed = File.ReadAllBytes(hedPath);
            var entries = ReadPgIndex(hed, wadLength);
            output.WriteLine($"PG {name}: {entries.Count} entries, HED SHA256 {Hash(hed)}.");
            Assert.Equal(expectedSha256, Hash(hed));
            Assert.Equal(expectedEntries, entries.Count);
            foreach (var entry in entries)
            {
                var identity = $"PG:streams/streamsn.wad@{entry.Offset:X}+{entry.Length}";
                ranges.TryAdd((entry.Offset, entry.Length),
                    new DspSource("PG", identity, wadPath, entry.Offset, entry.Length));
            }
        }

        output.WriteLine($"PG: {ranges.Count} distinct physical indexed WAD ranges ({wadLength} carrier bytes).");
        Assert.Equal(4706, ranges.Count);
        Assert.Equal(151207936, wadLength);
        result.AddRange(ranges.Values.OrderBy(static entry => entry.Offset).ThenBy(static entry => entry.Length));
        return result;
    }

    // Independent, deliberately explicit reader for these five sector-addressed plaintext HEDs.
    // Does not reuse automatic same-stem WAD discovery or heuristically select a language.
    private static List<(long Offset, int Length)> ReadPgIndex(byte[] hed, long wadLength)
    {
        var result = new List<(long Offset, int Length)>();
        var position = 0;
        var ended = false;
        while (position + 4 <= hed.Length)
        {
            var sector = BinaryPrimitives.ReadUInt32LittleEndian(hed.AsSpan(position));
            position += 4;
            if (sector == uint.MaxValue)
            {
                ended = true;
                break;
            }

            Assert.True(position + 4 <= hed.Length);
            var rawLength = BinaryPrimitives.ReadUInt32LittleEndian(hed.AsSpan(position));
            position += 4;
            Assert.Equal(0u, rawLength & 0x80000000); // No external-file entries in this gate.
            Assert.InRange(rawLength, 104u, (uint)int.MaxValue);
            var nameStart = position;
            while (position < hed.Length && hed[position] != 0)
            {
                Assert.InRange(hed[position], (byte)0x20, (byte)0x7E);
                position++;
            }

            Assert.True(position < hed.Length && position > nameStart);
            var name = Encoding.ASCII.GetString(hed, nameStart, position - nameStart);
            Assert.StartsWith("\\streams\\", name, StringComparison.OrdinalIgnoreCase);
            position++;
            var aligned = (position + 3) & ~3;
            Assert.True(aligned <= hed.Length);
            position = aligned;
            // These explicitly selected Wii indexes must name this one carrier directly;
            // do not discard a foreign disc-region tag and silently reuse its low bits.
            Assert.Equal(0u, sector & 0xFF000000);
            var offset = sector * 2048L;
            Assert.InRange(offset, 0, wadLength - rawLength);
            result.Add((offset, (int)rawLength));
        }

        Assert.True(ended, "PG HED lacks its terminal sentinel.");
        Assert.Equal(hed.Length, position);
        return result;
    }

    private static bool HasProfile(ReadOnlySpan<byte> header, long length)
    {
        if (header.Length < 0x60 || length < 0x68)
        {
            return false;
        }

        var samples = BinaryPrimitives.ReadUInt32BigEndian(header);
        var nibbles = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        var rate = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        var frames = (samples + 13L) / 14;
        return samples is > 0 and <= int.MaxValue && rate is >= 4000 and <= 192000
                                                  && BinaryPrimitives.ReadUInt16BigEndian(header[0x0C..]) <= 1
                                                  && BinaryPrimitives.ReadUInt16BigEndian(header[0x0E..]) == 0
                                                  && nibbles == frames * 16 && length == 0x60 + frames * 8;
    }

    private static void ValidateIndependentProfile(byte[] data, string identity)
    {
        Assert.True(HasProfile(data, data.Length), $"Not the stored DSP profile: {identity}");
        Assert.Equal(data[0x60], BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(0x3E)));
        for (var offset = 0x60; offset < data.Length; offset += 8)
        {
            Assert.True(data[offset] >> 4 <= 7, $"Invalid DSP predictor at {offset:X}: {identity}");
        }
    }

    private static byte[] ReadStrictPcm(string path, byte[] source, string identity)
    {
        var rate = checked((int)BinaryPrimitives.ReadUInt32BigEndian(source.AsSpan(8)));
        var samples = BinaryPrimitives.ReadUInt32BigEndian(source);
        Assert.True(File.Exists(path), $"No produced WAV for {identity}: {path}");
        var data = File.ReadAllBytes(path);
        var readable = RiffWaveReader.TryRead(data, out var info);
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(path, rate, 1),
            $"Invalid produced PCM WAV for {identity}: expected {rate} Hz mono; " +
            $"readable={readable}, actual={info}; {data.Length} bytes at {path}");
        Assert.Equal(data.Length - 8L, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)));
        Assert.True(readable);
        Assert.Equal(samples * 2L, info.DataLength);
        Assert.Equal(data.Length, info.DataOffset + info.DataLength);
        return data.AsSpan(info.DataOffset, info.DataLength).ToArray();
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexString(SHA256.HashData(data));
    }

    private static bool HasZeroCoefficients(ReadOnlySpan<byte> data)
    {
        return data.Slice(0x1C, 32).IndexOfAnyExcept((byte)0) < 0;
    }

    private sealed record DspSource(string Family, string Identity, string FilePath, long Offset, int Length)
    {
        public byte[] Read()
        {
            using var stream = File.OpenRead(FilePath);
            Assert.InRange(Offset, 0, stream.Length - Length);
            stream.Position = Offset;
            var data = new byte[Length];
            stream.ReadExactly(data);
            return data;
        }
    }

    private sealed class FamilySummary(string name) : IDisposable
    {
        private readonly IncrementalHash _pcmHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly SortedDictionary<int, int> _rates = [];
        private readonly IncrementalHash _sourceHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private int _loopFlags;
        private long _negativeClips;
        private int _nonzeroInitialHistories;
        private int _partialFinalFrames;
        private long _positiveClips;
        private int _predictorMask;
        private long _sampleCount;
        private long _sourceBytes;
        private int _zeroCoefficientTables;
        public int Count { get; private set; }

        public void Dispose()
        {
            _sourceHash.Dispose();
            _pcmHash.Dispose();
        }

        public void Add(DspSource source, byte[] data, byte[] pcm)
        {
            Count++;
            if (HasZeroCoefficients(data))
            {
                _zeroCoefficientTables++;
            }

            _sourceBytes += data.Length;
            _sampleCount += pcm.Length / 2;
            var rate = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
            _rates[rate] = _rates.GetValueOrDefault(rate) + 1;
            if (BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(0x0C)) != 0)
            {
                _loopFlags++;
            }

            if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(0x40)) != 0)
            {
                _nonzeroInitialHistories++;
            }

            if (BinaryPrimitives.ReadUInt32BigEndian(data) % 14 != 0)
            {
                _partialFinalFrames++;
            }

            for (var offset = 0x60; offset < data.Length; offset += 8)
            {
                _predictorMask |= 1 << (data[offset] >> 4);
            }

            for (var offset = 0; offset < pcm.Length; offset += 2)
            {
                var sample = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(offset));
                if (sample == short.MinValue)
                {
                    _negativeClips++;
                }

                if (sample == short.MaxValue)
                {
                    _positiveClips++;
                }
            }

            _sourceHash.AppendData(Encoding.UTF8.GetBytes(source.Identity + "\0" + Hash(data) + "\n"));
            _pcmHash.AppendData(Encoding.UTF8.GetBytes(source.Identity + "\0" + Hash(pcm) + "\n"));
        }

        public object Snapshot()
        {
            return new
            {
                Family = name,
                Count,
                SourceBytes = _sourceBytes,
                Samples = _sampleCount,
                Rates = _rates,
                LoopFlags = _loopFlags,
                NonzeroInitialHistories = _nonzeroInitialHistories,
                PartialFinalFrames = _partialFinalFrames,
                PredictorMask = _predictorMask,
                ZeroCoefficientTables = _zeroCoefficientTables,
                MinimumPcm16Samples = _negativeClips,
                MaximumPcm16Samples = _positiveClips,
                SourceManifestSha256 = Convert.ToHexString(_sourceHash.GetCurrentHash()),
                PcmManifestSha256 = Convert.ToHexString(_pcmHash.GetCurrentHash())
            };
        }

        public void AssertPinned(int count, long sourceBytes, long samples, int zeroCoefficientTables, int loopFlags,
            string sourceManifestSha256, string pcmManifestSha256)
        {
            Assert.Equal(count, Count);
            Assert.Equal(sourceBytes, _sourceBytes);
            Assert.Equal(samples, _sampleCount);
            Assert.Equal(zeroCoefficientTables, _zeroCoefficientTables);
            Assert.Equal(loopFlags, _loopFlags);
            Assert.Equal(0, _nonzeroInitialHistories);
            Assert.Equal(0, _partialFinalFrames);
            Assert.Equal(255, _predictorMask);
            Assert.Equal(count, Assert.Single(_rates).Value);
            Assert.Equal(22050, Assert.Single(_rates).Key);
            Assert.Equal(sourceManifestSha256, Convert.ToHexString(_sourceHash.GetCurrentHash()));
            Assert.Equal(pcmManifestSha256, Convert.ToHexString(_pcmHash.GetCurrentHash()));
        }
    }
}