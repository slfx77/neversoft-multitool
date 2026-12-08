using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports bounded THPS1/2/3 audio state transitions and ordered untimed writes.</summary>
public static class GbcAudioEventsCommand
{
    internal const int ExportStepLimit = 3600;
    internal const int ExportEventLimit = 65536;
    internal const int ExportByteLimit = 32 * 1024 * 1024;

    private const string ExportSchedulePolicy =
        "Zero-based steps each enqueue one native VBlank (byte counters +1 frame/+3 rate, then selected-bank mapping) and drain all pending work. Requests run once before step 0. There are no interrupts within a drain, cycle timestamps, APU simulation or PCM samples.";

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcAudioEventsCommand.Create.input.Help") };
        var music = new Option<int>("--music")
        {
            Required = true,
            Description = CliHelp.Get("CLI.Help.GbcAudioEventsCommand.Create.music.Help")
        };
        var effect = new Option<int?>("--effect")
        { Description = CliHelp.Get("CLI.Help.GbcAudioEventsCommand.Create.effect.Help") };
        var vblanks = new Option<int>("--steps", "--vblanks")
        {
            DefaultValueFactory = _ => 120,
            Description = CliHelp.Get("CLI.Help.GbcAudioEventsCommand.Create.vblanks.Help")
        };
        var output = new Option<string?>("-o", "--output")
        { Description = CliHelp.Get("CLI.Help.GbcAudioEventsCommand.Create.output.Help") };
        var command = new Command("gbc-audio-events",
            CliHelp.Get("CLI.Help.GbcAudioEventsCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(music);
        command.Options.Add(effect);
        command.Options.Add(vblanks);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!,
            result.GetValue(music), result.GetValue(effect), result.GetValue(vblanks), result.GetValue(output),
            token));
        });
        return command;
    }

    internal static int Execute(string input, int music, int? effect, int vblanks,
        string? outputDirectory, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (vblanks < 1 || vblanks > ExportStepLimit)
            {
                throw new ArgumentOutOfRangeException(nameof(vblanks), "Explicit steps must be 1..3600");
            }

            using var source = GbcCartridgeInput.Open(input, token,
                static length => length is 1048576 or 2097152);
            if (source.Length is not (1048576 or 2097152))
            {
                throw new InvalidDataException("Unsupported THPS1/2/3 GBC cartridge extent");
            }

            var rom = new byte[(int)source.Length];
            source.ReadExactly(rom);
            if (Hash(rom) == GbcThps3AudioCatalog.SupportedSha256)
            {
                return GbcAudioEventsThps3Export.Execute(input, rom, music, effect, vblanks, outputDirectory, token);
            }

            if ((uint)music >= GbcThps12AudioCatalog.MusicSlotCount)
            {
                throw new ArgumentOutOfRangeException(nameof(music), "THPS1/2 music slot must be 0..14");
            }

            var catalog = GbcThps12AudioCatalog.Load(rom, token);
            if (effect.HasValue && (uint)effect.Value >= catalog.EffectSlotCount)
            {
                throw new ArgumentOutOfRangeException(nameof(effect),
                    $"Effect slot must be 0..{catalog.EffectSlotCount - 1}");
            }

            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-audio-events"));
            var sources = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            var names = new[]
            {
                "initial-state.bin", "requested-state.bin", "final-state.bin", "gbc-audio-events.json",
                "gbc-audio-events-manifest.json"
            };
            var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Check the whole fixed plan before running the sequencer or publishing files.
            foreach (var name in names)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, name, "GBC audio events");
                if (!destinations.TryAdd(name, path))
                {
                    throw new InvalidDataException("Duplicate GBC audio output");
                }

                if (Directory.Exists(path))
                {
                    throw new InvalidDataException("GBC audio destination is a directory");
                }

                for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
                {
                    if (File.Exists(parent))
                    {
                        throw new InvalidDataException("GBC audio destination parent is a file");
                    }
                }

                sources.RejectAliases(path);
            }

            var sequencer = GbcThps12AudioSequencer.CreateCold(catalog);
            var initial = sequencer.CaptureState();
            sequencer.SelectMusic(music);
            var requestResult = effect.HasValue ? sequencer.RequestEffect(effect.Value).ToString() : null;
            var requested = sequencer.CaptureState();
            var selection = new Selection(music, effect, requestResult,
                "Cold zeroed 288-byte state, native initialization in bank 1, then SelectMusic and optional RequestEffect once before step 0; the native effect priority/repeat gate is applied.",
                catalog.MusicSelections[music], catalog.GetMusicDescriptor(requested.SelectedBank, music),
                effect.HasValue ? catalog.GetEffectDescriptor(requested.SelectedBank, effect.Value) : null);
            var steps = new List<Step>(vblanks);
            var eventCount = sequencer.InitialRegisterWrites.Count;
            for (var index = 0; index < vblanks; index++)
            {
                token.ThrowIfCancellationRequested();
                var remaining = ExportEventLimit - eventCount;
                if (remaining < 1)
                {
                    throw new InvalidDataException("GBC audio export exceeds 65,536 register events");
                }

                sequencer.EnqueueVBlank();
                var drain = sequencer.DrainPendingWork(
                    new GbcThps12AudioSequencer.ExecutionBounds(MaxPhases: 4, MaxRegisterWrites: remaining), token);
                eventCount = checked(eventCount + drain.Writes.Count);
                steps.Add(new Step(index, drain.Phases, drain.Drained, Metadata(drain.State), drain.Writes));
            }

            var final = sequencer.CaptureState();
            var materialized = new List<(string Path, byte[] Bytes)>();
            var artifacts = new List<Artifact>();
            var total = 0;
            Add("initial-state.bin", initial.NativeBytes.ToArray());
            Add("requested-state.bin", requested.NativeBytes.ToArray());
            Add("final-state.bin", final.NativeBytes.ToArray());
            Add("gbc-audio-events.json", SerializeBounded(new Events(1, catalog.RomSha256, ExportSchedulePolicy,
                    sequencer.InitialRegisterWrites, steps), GbcAudioEventsJsonContext.Default.Events,
                ExportByteLimit - total));
            var manifest = new Manifest(1, Path.GetFileName(input), catalog.RomSha256, catalog.TitleId,
                catalog.TitleName, GbcCartridgeHeader.Read(rom), GbcThps12AudioCatalog.TimingPolicy,
                ExportSchedulePolicy, GbcThps12AudioCatalog.SequenceExtentStatus, vblanks, eventCount,
                ExportStepLimit, ExportEventLimit, ExportByteLimit, catalog.AudioStateAddress,
                catalog.ChannelStateStride, new Catalog(catalog.Banks, catalog.MusicSelections,
                    catalog.BankSelectionTableSource, catalog.UninterpretedBankSelectionTail,
                    catalog.EffectPriorityTableSource, catalog.SelectorRoutineSource,
                    catalog.EffectRequestRoutineSource),
                selection, Metadata(initial), Metadata(requested), Metadata(final), artifacts.ToArray());
            Add("gbc-audio-events-manifest.json", SerializeBounded(manifest,
                GbcAudioEventsJsonContext.Default.Manifest, ExportByteLimit - total));
            // All serialization and bounds checks finish before the first publication.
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

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcAudioEvents.Completed", eventCount, vblanks, Markup.Escape(root)));
            return 0;

            void Add(string name, byte[] bytes)
            {
                token.ThrowIfCancellationRequested();
                if (bytes.Length > ExportByteLimit - total)
                {
                    throw new InvalidDataException("GBC audio export exceeds 32 MiB");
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

    private static StateMetadata Metadata(GbcThps12AudioSequencer.Snapshot state)
    {
        return new StateMetadata(state.MappedBank, state.SelectedBank, state.SelectedMusic, state.NextPhase.ToString(),
            state.WriteOrdinal, state.NativeBytes.Count, Hash(state.NativeBytes.ToArray()));
    }

    internal static byte[] SerializeBounded<T>(T value, JsonTypeInfo<T> type, int maximumBytes)
    {
        using var stream = new BoundedMemoryStream(maximumBytes);
        JsonSerializer.Serialize(stream, value, type);
        return stream.ToArray();
    }

    internal static IEnumerable<string> AdjacentSources(string input, CancellationToken token)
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

    internal sealed record StateMetadata(
        int MappedBank,
        int SelectedBank,
        byte SelectedMusic,
        string NextPhase,
        ulong WriteOrdinal,
        int Bytes,
        string Sha256);

    internal sealed record Step(
        int Index,
        int Phases,
        bool Drained,
        StateMetadata After,
        IReadOnlyList<GbcThps12AudioSequencer.RegisterWrite> Writes);

    internal sealed record Events(
        int SchemaVersion,
        string SourceSha256,
        string SchedulePolicy,
        IReadOnlyList<GbcThps12AudioSequencer.RegisterWrite> NativeInitialization,
        IReadOnlyList<Step> Steps);

    internal sealed record Catalog(
        IReadOnlyList<GbcThps12AudioCatalog.AudioBank> Banks,
        IReadOnlyList<GbcThps12AudioCatalog.MusicSelection> MusicSelections,
        GbcThps12AudioCatalog.SourceRange BankSelectionTableSource,
        GbcThps12AudioCatalog.SourceRange UninterpretedBankSelectionTail,
        GbcThps12AudioCatalog.SourceRange EffectPriorityTableSource,
        GbcThps12AudioCatalog.SourceRange SelectorRoutineSource,
        GbcThps12AudioCatalog.SourceRange EffectRequestRoutineSource);

    internal sealed record Selection(
        int MusicSlot,
        int? EffectSlot,
        string? EffectRequestResult,
        string RequestPolicy,
        GbcThps12AudioCatalog.MusicSelection MusicSelector,
        GbcThps12AudioCatalog.Descriptor MusicDescriptor,
        GbcThps12AudioCatalog.Descriptor? EffectDescriptor);

    internal sealed record Artifact(string Path, int Bytes, string Sha256);

    internal sealed record Manifest(
        int SchemaVersion,
        string SourceName,
        string SourceSha256,
        string TitleId,
        string TitleName,
        GbcCartridgeHeader Header,
        string TimingPolicy,
        string SchedulePolicy,
        string SequenceExtentPolicy,
        int VBlanks,
        int EventCount,
        int MaximumVBlanks,
        int MaximumEvents,
        int MaximumOutputBytes,
        int NativeStateAddress,
        int ChannelStateStride,
        Catalog Catalog,
        Selection Selection,
        StateMetadata InitialState,
        StateMetadata RequestedState,
        StateMetadata FinalState,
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
                throw new InvalidDataException("GBC audio export exceeds 32 MiB");
            }
        }
    }
}
