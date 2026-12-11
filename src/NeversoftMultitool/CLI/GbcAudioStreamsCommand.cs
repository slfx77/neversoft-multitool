using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports verified THPS3 packed wave resources and explicit untimed timer transitions.</summary>
public static class GbcAudioStreamsCommand
{
    internal const int ExportEventLimit = 65536;
    internal const int ExportByteLimit = 32 * 1024 * 1024;
    private const byte InitialNr51 = 0xFF;
    private const int InitialInterruptedBank = 0x3D;
    private const string AuditionName = "wave-memory-audition.wav";
    private const string AuditionPolicy =
        "The optional WAV presents all stored nibbles in memory order at the nominal 8192 Hz, mapping each nibble n to n*4369-32768. Its duration is a property of this audition; actual wave-channel playback depends on retriggering, interrupt timing and mixer state.";
    private static readonly string[] StreamArtifactNames =
    [
        "descriptor.bin", "wave-ram-blocks.bin", "u4-memory-order.bin", "final-state.bin", "timer-events.json"
    ];

    private const string ExportSchedulePolicy =
        "Each stream starts independently with eight zeroed native bytes and write ordinal zero. RequestStream applies the native priority gate once with pre-setup NR51=FF, then one explicit timer service per stored block uses interrupted bank 3D and streaming mode enabled. Steps are untimed; no CPU interrupts, timer frequency, sequence playback, APU simulation or PCM rendering are modeled.";

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcAudioStreamsCommand.Create.input.Help") };
        var stream = new Option<int?>("--stream")
        { Description = CliHelp.Get("CLI.Help.GbcAudioStreamsCommand.Create.stream.Help") };
        var output = new Option<string?>("-o", "--output")
        { Description = CliHelp.Get("CLI.Help.GbcAudioStreamsCommand.Create.output.Help") };
        var audition = new Option<bool>("--audition-wav")
        { Description = CliHelp.Get("CLI.Help.GbcAudioStreamsCommand.Create.audition.Help") };
        var command = new Command("gbc-audio-streams",
            CliHelp.Get("CLI.Help.GbcAudioStreamsCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(stream);
        command.Options.Add(output);
        command.Options.Add(audition);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!,
                result.GetValue(stream), result.GetValue(output), token, result.GetValue(audition)));
        });
        return command;
    }

    internal static int Execute(string input, int? stream, string? outputDirectory,
        CancellationToken token = default, bool auditionWav = false)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (stream.HasValue && (uint)stream.Value >= GbcThps3AudioCatalog.StreamCount)
            {
                throw new ArgumentOutOfRangeException(nameof(stream), "Stream must be 0..7");
            }

            using var source = GbcCartridgeInput.Open(input, token,
                static length => length == GbcThps3AudioCatalog.SupportedRomBytes);
            if (source.Length != GbcThps3AudioCatalog.SupportedRomBytes)
            {
                throw new InvalidDataException("Unsupported THPS3 GBC cartridge extent");
            }

            var rom = new byte[(int)source.Length];
            source.ReadExactly(rom);
            var catalog = GbcThps3AudioCatalog.Load(rom, token);
            int[] selected = stream.HasValue
                ? [stream.Value]
                : Enumerable.Range(0, GbcThps3AudioCatalog.StreamCount).ToArray();
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-audio-streams"));
            var sources = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            var names = new List<string> { "game-selectors.bin", "wave-descriptors.bin" };
            foreach (var bank in catalog.Drivers.Select(driver => driver.Bank))
            {
                names.Add($"drivers/{bank:x2}-primary.bin");
                names.Add($"drivers/{bank:x2}-secondary.bin");
            }

            foreach (var index in selected)
            {
                names.AddRange(StreamArtifactNames.Select(name => $"stream_{index:D2}/{name}"));
                if (auditionWav)
                {
                    names.Add($"stream_{index:D2}/{AuditionName}");
                }
            }

            names.Add("gbc-audio-streams-manifest.json");
            var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Preflight the entire plan, including the last manifest, before materializing or publishing.
            foreach (var name in names)
            {
                token.ThrowIfCancellationRequested();
                var path = ArchiveExtractionPath.GetContainedPath(root, name, "GBC audio streams");
                if (!destinations.TryAdd(name, path))
                {
                    throw new InvalidDataException("Duplicate GBC audio stream output");
                }

                if (Directory.Exists(path))
                {
                    throw new InvalidDataException("GBC audio stream destination is a directory");
                }

                for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
                {
                    if (File.Exists(parent))
                    {
                        throw new InvalidDataException("GBC audio stream destination parent is a file");
                    }
                }

                sources.RejectAliases(path);
            }

            var materialized = new List<(string Path, byte[] Bytes)>();
            var artifacts = new List<Artifact>();
            var total = 0;
            var eventCount = 0;
            var blockCount = 0;
            Add("game-selectors.bin", catalog.ReadGameSelectorTable());
            Add("wave-descriptors.bin", catalog.ReadStreamDescriptorTable());
            foreach (var bank in catalog.Drivers.Select(driver => driver.Bank))
            {
                Add($"drivers/{bank:x2}-primary.bin", catalog.ReadPrimaryTable(bank));
                Add($"drivers/{bank:x2}-secondary.bin", catalog.ReadSecondaryTable(bank));
            }

            foreach (var index in selected)
            {
                token.ThrowIfCancellationRequested();
                var descriptor = catalog.Streams[index];
                var machine = GbcThps3WaveStream.Restore(catalog, new byte[GbcThps3WaveStream.NativeStateBytes]);
                var initial = Metadata(machine.CaptureState());
                var request = machine.RequestStream(index, InitialNr51, Budget(), token);
                if (!request.Accepted)
                {
                    throw new InvalidDataException("Cold THPS3 wave request was unexpectedly rejected");
                }

                eventCount += request.Writes.Count;
                var steps = new List<TimerStep>(descriptor.Blocks);
                for (var block = 0; block < descriptor.Blocks; block++)
                {
                    var service = machine.ServiceTimer(InitialInterruptedBank, true, Budget(), token);
                    if (!service.Copied || service.Block == null || service.Block.StreamIndex != index
                        || service.Block.BlockIndex != block || service.FinalBlock != (block == descriptor.Blocks - 1))
                    {
                        throw new InvalidDataException("THPS3 wave timer diverged from its verified source extent");
                    }

                    eventCount += service.Writes.Count;
                    blockCount++;
                    steps.Add(new TimerStep(block, service.FinalBlock, service.RestoredBank, service.Block,
                        Metadata(service.State), service.Writes));
                }

                var final = machine.CaptureState();
                Add($"stream_{index:D2}/descriptor.bin", catalog.ReadStreamDescriptor(index));
                Add($"stream_{index:D2}/wave-ram-blocks.bin", catalog.ReadPackedStream(index));
                var values = catalog.ReadNibbleIndices(index);
                Add($"stream_{index:D2}/u4-memory-order.bin", values);
                if (auditionWav)
                {
                    Add($"stream_{index:D2}/{AuditionName}", GbcThps3WaveAudition.EncodeWav(values));
                }
                Add($"stream_{index:D2}/final-state.bin", final.NativeBytes.ToArray());
                var trace = new Trace(1, catalog.RomSha256, index, ExportSchedulePolicy, InitialNr51, InitialInterruptedBank,
                    true, initial, request.Accepted, Metadata(request.State), request.Writes, steps, Metadata(final));
                Add($"stream_{index:D2}/timer-events.json", SerializeBounded(trace,
                    GbcAudioStreamsJsonContext.Default.Trace, ExportByteLimit - total));
            }

            var manifest = new Manifest(1, Path.GetFileName(input), catalog.RomSha256, catalog.TitleId,
                GbcCartridgeHeader.Read(rom), GbcThps3AudioCatalog.SequenceExtentPolicy,
                GbcThps3AudioCatalog.StreamExtentPolicy, GbcThps3AudioCatalog.NibblePolicy,
                auditionWav ? $"{ExportSchedulePolicy} {AuditionPolicy}" : ExportSchedulePolicy,
                InitialNr51, InitialInterruptedBank, true, GbcThps3WaveStream.NativeStateAddress, selected,
                blockCount, eventCount, ExportEventLimit, ExportByteLimit,
                new Catalog(catalog.GameSelectorTable, catalog.StreamDescriptorTable, catalog.GameSelectors,
                    catalog.Drivers, catalog.Streams), artifacts.ToArray());
            Add("gbc-audio-streams-manifest.json", SerializeBounded(manifest,
                GbcAudioStreamsJsonContext.Default.Manifest, ExportByteLimit - total));
            // Bounds and all serialization finish before the first transactional publication.
            foreach (var item in materialized)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(item.Path);
            }

            foreach (var item in materialized)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, sources,
                    temporary => File.WriteAllBytes(temporary, item.Bytes), token);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcAudioStreams.Completed", selected.Length, eventCount, Markup.Escape(root)));
            return 0;

            GbcThps3WaveStream.ExecutionBounds Budget()
            {
                var remaining = ExportEventLimit - eventCount;
                if (remaining < 1)
                {
                    throw new InvalidDataException("GBC audio stream export exceeds 65,536 events");
                }

                return new GbcThps3WaveStream.ExecutionBounds(Math.Min(24, remaining));
            }

            void Add(string name, byte[] bytes)
            {
                token.ThrowIfCancellationRequested();
                if (bytes.Length > ExportByteLimit - total)
                {
                    throw new InvalidDataException("GBC audio stream export exceeds 32 MiB");
                }

                total += bytes.Length;
                materialized.Add((destinations[name], bytes));
                artifacts.Add(new Artifact(name, bytes.Length, Hash(bytes)));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or UnauthorizedAccessException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static StateMetadata Metadata(GbcThps3WaveStream.Snapshot state)
    {
        var bytes = state.NativeBytes.ToArray();
        return new StateMetadata(bytes.Length, Convert.ToHexStringLower(bytes), Hash(bytes), state.WriteOrdinal);
    }

    internal static byte[] SerializeBounded<T>(T value, JsonTypeInfo<T> type, int maximumBytes)
    {
        using var output = new BoundedMemoryStream(maximumBytes);
        JsonSerializer.Serialize(output, value, type);
        return output.ToArray();
    }

    private static IEnumerable<string> AdjacentSources(string input, CancellationToken token)
    {
        var count = 0;
        long total = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(input))!))
        {
            token.ThrowIfCancellationRequested();
            total += new FileInfo(path).Length;
            if (++count > 4096 || total > 128 * 1024 * 1024)
            {
                throw new InvalidDataException("GBC adjacent source inventory exceeds its bound");
            }

            yield return path;
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record StateMetadata(int Bytes, string Hex, string Sha256, ulong WriteOrdinal);

    internal sealed record TimerStep(
        int Index,
        bool FinalBlock,
        int RestoredBank,
        GbcThps3AudioCatalog.SourceBlock Block,
        StateMetadata After,
        IReadOnlyList<GbcThps3WaveStream.RegisterWrite> Writes);

    internal sealed record Trace(
        int SchemaVersion,
        string SourceSha256,
        int StreamIndex,
        string SchedulePolicy,
        byte PreSetupNr51,
        int InterruptedBank,
        bool StreamingModeEnabled,
        StateMetadata InitialState,
        bool RequestAccepted,
        StateMetadata RequestedState,
        IReadOnlyList<GbcThps3WaveStream.RegisterWrite> SetupWrites,
        IReadOnlyList<TimerStep> Steps,
        StateMetadata FinalState);

    internal sealed record Catalog(
        GbcThps3AudioCatalog.SourceRange GameSelectorTable,
        GbcThps3AudioCatalog.SourceRange StreamDescriptorTable,
        IReadOnlyList<GbcThps3AudioCatalog.GameSelector> GameSelectors,
        IReadOnlyList<GbcThps3AudioCatalog.Driver> Drivers,
        IReadOnlyList<GbcThps3AudioCatalog.WaveStream> Streams);

    internal sealed record Artifact(string Path, int Bytes, string Sha256);

    internal sealed record Manifest(
        int SchemaVersion,
        string SourceName,
        string SourceSha256,
        string TitleId,
        GbcCartridgeHeader Header,
        string SequenceExtentPolicy,
        string StreamExtentPolicy,
        string NibblePolicy,
        string SchedulePolicy,
        byte PreSetupNr51,
        int InterruptedBank,
        bool StreamingModeEnabled,
        int NativeStateAddress,
        IReadOnlyList<int> SelectedStreams,
        int BlockCount,
        int EventCount,
        int MaximumEvents,
        int MaximumOutputBytes,
        Catalog Catalog,
        IReadOnlyList<Artifact> Artifacts);

    private sealed class BoundedMemoryStream(int maximumBytes) : MemoryStream
    {
        private readonly int _maximumBytes = maximumBytes;

        public override void Write(byte[] buffer, int offset, int count)
        {
            Require(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Require(buffer.Length);
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            Require(1);
            base.WriteByte(value);
        }

        private void Require(int count)
        {
            if (Position > _maximumBytes - (long)count)
            {
                throw new InvalidDataException("GBC audio stream export exceeds 32 MiB");
            }
        }
    }
}
