using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class AudioBankCancellationTests
{
    private static readonly byte[] ExistingSecond = "existing second output must survive"u8.ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreCanceled_AllPublicAndInjectedRoutesThrowWithoutIo(bool fsb)
    {
        using var scratch = new ScratchDirectory();
        var fixture = new BankFixture(fsb);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        var missing = Path.Combine(scratch.Path, fsb ? "missing.fsb" : "missing_xma.wad");
        var output = Path.Combine(scratch.Path, "not-created");
        Action[] routes = fsb
            ?
            [
                () => Fsb3AudioBank.Probe(missing, token),
                () => Fsb3AudioBank.Probe(fixture.Data, token),
                () => Fsb3AudioBank.IsFsb3(missing, token),
                () => Fsb3AudioBank.IsFsb3(fixture.Data, token),
                () => Fsb3AudioBank.CreatePlayableStream(fixture.Data, 0, token),
                () => Fsb3AudioBank.ExtractEncoded(missing, output, token),
                () => Fsb3AudioBank.ExtractEncoded(missing, "bank", output, token),
                () => Fsb3AudioBank.ExtractEncoded(fixture.Data, "bank", output, token),
                () => Fsb3AudioBank.ConvertToWav(missing, output, token),
                () => Fsb3AudioBank.ConvertToWav(missing, "bank", output, token),
                () => Fsb3AudioBank.ConvertToWav(fixture.Data, "bank", output, token),
                () => Fsb3AudioBank.ConvertSingleToWav(missing, 0, output, token),
                () => Fsb3AudioBank.ConvertSingleToWav(fixture.Data, "bank", 0, output, token),
                () => fixture.Convert(output, NeverTranscode, token),
                () => fixture.ConvertSingle(output, 0, NeverTranscode, token)
            ]
            :
            [
                () => ThawXmaBank.Probe(missing, token),
                () => ThawXmaBank.Probe(fixture.Data, fixture.Index, token),
                () => ThawXmaBank.CreatePlayableStream(fixture.Data, fixture.Index, 0, token),
                () => ThawXmaBank.ExtractEncoded(missing, "bank", output, token),
                () => ThawXmaBank.ExtractEncoded(fixture.Data, fixture.Index, "bank", output, token),
                () => ThawXmaBank.ConvertToWav(missing, "bank", output, token),
                () => ThawXmaBank.ConvertToWav(fixture.Data, fixture.Index, "bank", output, token),
                () => ThawXmaBank.ConvertSingleToWav(missing, 0, output, token),
                () => ThawXmaBank.ConvertSingleToWav(fixture.Data, fixture.Index, "bank", 0, output, token),
                () => fixture.Convert(output, NeverTranscode, token),
                () => fixture.ConvertSingle(output, 0, NeverTranscode, token)
            ];
        foreach (var route in routes)
        {
            Assert.ThrowsAny<OperationCanceledException>(route);
        }

        using var input = new MemoryStream(fixture.Data, false);
        Assert.ThrowsAny<OperationCanceledException>(() => fixture.Extract(input, output, token));
        Assert.Empty(Directory.GetFileSystemEntries(scratch.Path));
        fixture.AssertInputsUnchanged();
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    public void CancellationOnSecondDecoder_RetainsFirstCommitAndExistingSecond(bool fsb, int completion)
    {
        using var scratch = new ScratchDirectory();
        var fixture = new BankFixture(fsb);
        var bankDirectory = Directory.CreateDirectory(Path.Combine(scratch.Path, "bank")).FullName;
        var second = Path.Combine(bankDirectory, fixture.Stems[1] + ".wav");
        File.WriteAllBytes(second, ExistingSecond);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        byte[]? firstCommitted = null;

        Assert.ThrowsAny<OperationCanceledException>(() => fixture.Convert(scratch.Path, Decode, cancellation.Token));

        Assert.Equal(2, calls);
        Assert.NotNull(firstCommitted);
        Assert.Equal(firstCommitted, File.ReadAllBytes(Path.Combine(bankDirectory, fixture.Stems[0] + ".wav")));
        Assert.Equal(ExistingSecond, File.ReadAllBytes(second));
        Assert.Equal(2, Directory.GetFiles(bankDirectory).Length);
        AssertNoStages(scratch.Path);
        fixture.AssertInputsUnchanged();
        return;

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            Assert.Equal(cancellation.Token, token);
            Assert.Equal(bankDirectory, Path.GetDirectoryName(input));
            Assert.Equal(bankDirectory, Path.GetDirectoryName(output));
            Assert.StartsWith(".", Path.GetFileName(input));
            fixture.WriteWave(output, calls++);
            error = "decoder observed cancellation";
            if (calls == 1)
            {
                return true;
            }

            firstCommitted = File.ReadAllBytes(Path.Combine(bankDirectory, fixture.Stems[0] + ".wav"));
            cancellation.Cancel();
            if (completion == 2)
            {
                token.ThrowIfCancellationRequested();
            }

            if (completion == 3)
            {
                throw new IOException("decoder failed while cancellation was requested");
            }

            return completion == 1; // Both a false and a successful decoder return must still cancel.
        }
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    public void OrdinaryFailureOnSecondSample_ReportsActualCommittedCount(bool fsb, int failure)
    {
        using var scratch = new ScratchDirectory();
        var fixture = new BankFixture(fsb);
        var bankDirectory = Directory.CreateDirectory(Path.Combine(scratch.Path, "bank")).FullName;
        var second = Path.Combine(bankDirectory, fixture.Stems[1] + ".wav");
        File.WriteAllBytes(second, ExistingSecond);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        byte[]? firstCommitted = null;

        var result = fixture.Convert(scratch.Path, Decode, cancellation.Token);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(2, calls);
        Assert.NotNull(firstCommitted);
        Assert.Equal(firstCommitted, File.ReadAllBytes(Path.Combine(bankDirectory, fixture.Stems[0] + ".wav")));
        Assert.Equal(ExistingSecond, File.ReadAllBytes(second));
        Assert.Equal(2, Directory.GetFiles(bankDirectory).Length);
        AssertNoStages(scratch.Path);
        fixture.AssertInputsUnchanged();
        return;

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            Assert.Equal(cancellation.Token, token);
            error = "synthetic decoder failure";
            if (calls++ == 0)
            {
                fixture.WriteWave(output, 0);
                return true;
            }

            firstCommitted = File.ReadAllBytes(Path.Combine(bankDirectory, fixture.Stems[0] + ".wav"));
            File.WriteAllBytes(output, "partial or malformed WAV"u8.ToArray());
            if (failure == 1)
            {
                throw new IOException("synthetic decoder exception");
            }

            return failure == 2; // A claimed success with malformed PCM must fail validation.
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void SinglePreview_CancellationIsNeverConvertedToNull(bool fsb, bool decoderSuccess)
    {
        using var scratch = new ScratchDirectory();
        var fixture = new BankFixture(fsb);
        var bankDirectory = Directory.CreateDirectory(Path.Combine(scratch.Path, "bank")).FullName;
        var existing = Path.Combine(bankDirectory, fixture.Stems[1] + ".wav");
        File.WriteAllBytes(existing, ExistingSecond);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;

        Assert.ThrowsAny<OperationCanceledException>(() =>
            fixture.ConvertSingle(scratch.Path, 1, Decode, cancellation.Token));

        Assert.Equal(1, calls);
        Assert.Equal(ExistingSecond, File.ReadAllBytes(existing));
        Assert.Equal(existing, Assert.Single(Directory.GetFiles(bankDirectory)));
        AssertNoStages(scratch.Path);
        fixture.AssertInputsUnchanged();
        return;

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            Assert.Equal(cancellation.Token, token);
            Assert.Equal(bankDirectory, Path.GetDirectoryName(input));
            fixture.WriteWave(output, 1);
            error = "cancel preview";
            cancellation.Cancel();
            return decoderSuccess;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void EncodedPayloadRead_CancellationOrFailureRetainsEarlierSample(bool fsb, bool ordinaryFailure)
    {
        using var scratch = new ScratchDirectory();
        var fixture = new BankFixture(fsb);
        var bankDirectory = Directory.CreateDirectory(Path.Combine(scratch.Path, "bank")).FullName;
        var second = Path.Combine(bankDirectory, fixture.Stems[1] + fixture.EncodedExtensions[1]);
        File.WriteAllBytes(second, ExistingSecond);
        using var cancellation = new CancellationTokenSource();
        using var input = new ObservedReadStream(fixture.Data, fixture.SecondDataOffset, () =>
        {
            Assert.True(File.Exists(Path.Combine(bankDirectory, fixture.Stems[0] + fixture.EncodedExtensions[0])));
            if (ordinaryFailure)
            {
                throw new IOException("synthetic payload read failure");
            }

            cancellation.Cancel();
        });

        if (ordinaryFailure)
        {
            var result = fixture.Extract(input, scratch.Path, cancellation.Token);
            Assert.False(result.Success);
            Assert.False(result.Skipped);
            Assert.Equal(1, result.SamplesWritten);
            Assert.Equal("synthetic payload read failure", result.ErrorMessage);
        }
        else
        {
            Assert.ThrowsAny<OperationCanceledException>(() =>
                fixture.Extract(input, scratch.Path, cancellation.Token));
        }

        Assert.True(input.Triggered);
        Assert.InRange(input.MaximumReadRequest, 1, 81_920);
        Assert.Equal(fixture.Playable(0), File.ReadAllBytes(
            Path.Combine(bankDirectory, fixture.Stems[0] + fixture.EncodedExtensions[0])));
        Assert.Equal(ExistingSecond, File.ReadAllBytes(second));
        Assert.Equal(2, Directory.GetFiles(bankDirectory).Length);
        AssertNoStages(scratch.Path);
        fixture.AssertInputsUnchanged();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancellationDuringStructuralRead_StopsBeforeCreatingOutputDirectory(bool fsb)
    {
        using var scratch = new ScratchDirectory();
        var fixture = new BankFixture(fsb);
        using var cancellation = new CancellationTokenSource();
        using var input = new ObservedReadStream(fixture.Data, 0, cancellation.Cancel, 1);

        Assert.ThrowsAny<OperationCanceledException>(() => fixture.Extract(input, scratch.Path, cancellation.Token));

        Assert.True(input.Triggered);
        Assert.Empty(Directory.GetFileSystemEntries(scratch.Path));
        fixture.AssertInputsUnchanged();
    }

    private static bool NeverTranscode(string input, string output, out string error,
        CancellationToken cancellationToken)
    {
        error = "Unexpected decoder launch";
        throw new InvalidOperationException(error);
    }

    private static void AssertNoStages(string directory)
    {
        Assert.DoesNotContain(Directory.GetFiles(directory, "*", SearchOption.AllDirectories),
            path => Path.GetFileName(path).StartsWith('.'));
    }

    private delegate bool Transcoder(string input, string output, out string error,
        CancellationToken cancellationToken);

    private sealed class BankFixture
    {
        private readonly int[] _channels;
        private readonly bool _fsb;
        private readonly byte[] _originalData;
        private readonly byte[] _originalIndex;
        private readonly int[] _rates;

        public BankFixture(bool fsb)
        {
            _fsb = fsb;
            if (fsb)
            {
                Data = Fsb3AudioBankTests.BuildMixedBank();
                Index = [];
                Stems = ["00000_theme", "00001_voice"];
                EncodedExtensions = [".mp3", ".xma"];
                var bank = Fsb3AudioBank.Probe(Data)!;
                _rates = bank.Samples.Select(sample => sample.SampleRate).ToArray();
                _channels = bank.Samples.Select(sample => sample.Channels).ToArray();
                SecondDataOffset = bank.Samples[1].DataOffset;
            }
            else
            {
                var pair = ThawXmaBankTests.BuildPair();
                Data = pair.Wad;
                Index = pair.Index;
                Stems = ["0000_Anl_MBF_PitBull", $"0001_0x{pair.UnknownHash:X8}"];
                EncodedExtensions = [".xma", ".xma"];
                var bank = ThawXmaBank.Probe(Data, Index)!;
                _rates = bank.Samples.Select(sample => sample.SampleRate).ToArray();
                _channels = bank.Samples.Select(sample => sample.Channels).ToArray();
                SecondDataOffset = bank.Samples[1].DataOffset;
            }

            _originalData = Data.ToArray();
            _originalIndex = Index.ToArray();
        }

        public byte[] Data { get; }
        public byte[] Index { get; }
        public string[] Stems { get; }
        public string[] EncodedExtensions { get; }
        public long SecondDataOffset { get; }

        public AudioConvertResult Convert(string directory, Transcoder decoder, CancellationToken token)
        {
            return _fsb
                ? Fsb3AudioBank.ConvertToWav(Data, "bank", directory, decoder.Invoke, token)
                : ThawXmaBank.ConvertToWav(Data, Index, "bank", directory, decoder.Invoke, token);
        }

        public string? ConvertSingle(string directory, int sample, Transcoder decoder, CancellationToken token)
        {
            return _fsb
                ? Fsb3AudioBank.ConvertSingleToWav(Data, "bank", sample, directory, decoder.Invoke, token)
                : ThawXmaBank.ConvertSingleToWav(Data, Index, "bank", sample, directory, decoder.Invoke, token);
        }

        public AudioConvertResult Extract(Stream input, string directory, CancellationToken token)
        {
            return _fsb
                ? Fsb3AudioBank.ExtractEncoded(input, "bank", directory, token)
                : ThawXmaBank.ExtractEncoded(input, Index, "bank", directory, token);
        }

        public byte[] Playable(int sample)
        {
            return _fsb
                ? Fsb3AudioBank.CreatePlayableStream(Data, sample)
                : ThawXmaBank.CreatePlayableStream(Data, Index, sample);
        }

        public void WriteWave(string output, int sample)
        {
            WavWriter.WritePcm16(output, _rates[sample], _channels[sample], [123, -456, 789, -1234]);
        }

        public void AssertInputsUnchanged()
        {
            Assert.Equal(_originalData, Data);
            Assert.Equal(_originalIndex, Index);
        }
    }

    private sealed class ObservedReadStream(
        byte[] bytes,
        long selectedOffset,
        Action afterPayloadRead,
        int minimumRequest = 5)
        : MemoryStream(bytes, false)
    {
        public bool Triggered { get; private set; }
        public int MaximumReadRequest { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var position = Position;
            var read = base.Read(buffer, offset, count);
            Observe(position, count);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var position = Position;
            var read = base.Read(buffer);
            Observe(position, buffer.Length);
            return read;
        }

        private void Observe(long position, int requested)
        {
            MaximumReadRequest = Math.Max(MaximumReadRequest, requested);
            if (Triggered || position != selectedOffset || requested < minimumRequest)
            {
                return;
            }

            Triggered = true; // Ignore the parser's four-byte packet/signature probes.
            afterPayloadRead();
        }
    }

    private sealed class ScratchDirectory : IDisposable
    {
        private readonly string _outputRoot;

        public ScratchDirectory()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
                 directory != null;
                 directory = directory.Parent)
            {
                if (!File.Exists(System.IO.Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
                {
                    continue;
                }

                _outputRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory.FullName, "TestOutput"));
                Path = System.IO.Path.Combine(_outputRoot, "audio-bank-cancellation-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
                return;
            }

            throw new DirectoryNotFoundException("Could not locate repository TestOutput.");
        }

        public string Path { get; }

        public void Dispose()
        {
            var target = System.IO.Path.GetFullPath(Path);
            Assert.Equal(_outputRoot, System.IO.Path.GetDirectoryName(target));
            Assert.StartsWith("audio-bank-cancellation-", System.IO.Path.GetFileName(target));
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }
        }
    }
}