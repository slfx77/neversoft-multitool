using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class GbcAudioEventsThps3Export
{
    internal const string ExportTimingPolicy =
        "Ordered untimed bank3F register events and complete native driver bytes; no frame/cycle duration, interrupt clock, APU simulation or PCM samples.";

    internal const string ExportSchedulePolicy =
        "Cold zeroed111-byte context and original primary0 initialization, then SelectPrimary and optional gated RequestSecondary once before update0. Each zero-based update invokes original4006 once. Update count does not imply a frame count, cycle count or duration.";

    internal const string CatalogExtentPolicy =
        "Exact descriptor and initial order-list source ownership; complete command/instrument asset extents and timing are not inferred from neighboring pointers.";

    internal const string ExportSourceReadPolicy =
        "Allowed immutable source-read ranges, not consumed or exclusive asset extents. Fixed ROM bank0 and mapped bank3F supply sequence data; all111 driver bytes are preserved separately. Mutable payload addresses reject transactionally.";

    internal static int Execute(string input, byte[] rom, int music, int? effect, int updates,
        string? outputDirectory, CancellationToken token)
    {
        if ((uint)music >= GbcThps3AudioSequencer.PrimarySlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(music),
                "THPS3 primary slot must be 0..6; primary0 initializes");
        }

        if (effect.HasValue && (uint)effect.Value >= GbcThps3AudioSequencer.SecondarySlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(effect), "THPS3 effect slot must be 0..31");
        }

        if (updates is < 1 or > GbcAudioEventsCommand.ExportStepLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(updates));
        }

        var catalog = GbcThps3AudioCatalog.Load(rom, token);
        var driver = catalog.Drivers.Single(row => row.Bank == GbcThps3AudioSequencer.DriverBank);
        var primaryCatalog = driver.Sequences.Select(row => row with { ExtentPolicy = CatalogExtentPolicy }).ToArray();
        var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-audio-events"));
        var sources = SourceSafeOutputFile.PrepareSources(GbcAudioEventsCommand.AdjacentSources(input, token), token);
        var names = new[]
        {
            "initial-state.bin", "requested-state.bin", "final-state.bin", "gbc-audio-events.json",
            "gbc-audio-events-manifest.json"
        };
        var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            token.ThrowIfCancellationRequested();
            var path = ArchiveExtractionPath.GetContainedPath(root, name, "THPS3 audio events");
            if (!destinations.TryAdd(name, path))
            {
                throw new InvalidDataException("Duplicate THPS3 audio output");
            }

            if (Directory.Exists(path))
            {
                throw new InvalidDataException("THPS3 audio destination is a directory");
            }

            for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
            {
                if (File.Exists(parent))
                {
                    throw new InvalidDataException("THPS3 audio destination parent is a file");
                }
            }

            sources.RejectAliases(path);
        }

        var sequencer = GbcThps3AudioSequencer.CreateCold(catalog);
        var initial = sequencer.CaptureState();
        var primary = sequencer.SelectPrimary(music, cancellationToken: token);
        var secondary = effect.HasValue ? sequencer.RequestSecondary(effect.Value, cancellationToken: token) : null;
        var requested = sequencer.CaptureState();
        var eventCount = sequencer.InitialRegisterWrites.Count + primary.Writes.Count + (secondary?.Writes.Count ?? 0);
        var rows = new List<Update>(updates);
        for (var index = 0; index < updates; index++)
        {
            token.ThrowIfCancellationRequested();
            var remaining = GbcAudioEventsCommand.ExportEventLimit - eventCount;
            if (remaining < 1)
            {
                throw new InvalidDataException("THPS3 audio export exceeds 65,536 register events");
            }

            var result =
                sequencer.AdvanceUpdate(new GbcThps3AudioSequencer.ExecutionBounds(MaxRegisterWrites: remaining),
                    token);
            eventCount = checked(eventCount + result.Writes.Count);
            rows.Add(new Update(index, Metadata(result.State), result.SourceReads, result.Writes));
        }

        var final = sequencer.CaptureState();
        var files = new List<(string Path, byte[] Bytes)>();
        var artifacts = new List<Artifact>();
        var total = 0;
        Add("initial-state.bin", initial.NativeBytes.ToArray());
        Add("requested-state.bin", requested.NativeBytes.ToArray());
        Add("final-state.bin", final.NativeBytes.ToArray());
        var events = new Events(1, catalog.RomSha256, ExportSchedulePolicy, sequencer.InitialRegisterWrites,
            new Operation(Metadata(primary.State), primary.SourceReads, primary.Writes),
            secondary == null
                ? null
                : new Request(secondary.Accepted, Metadata(secondary.State), secondary.SourceReads, secondary.Writes),
            rows);
        Add("gbc-audio-events.json", GbcAudioEventsCommand.SerializeBounded(events,
            GbcAudioEventsThps3JsonContext.Default.Events, GbcAudioEventsCommand.ExportByteLimit - total));
        var fixedSource = new GbcThps3AudioCatalog.SourceRange(0, 0, 0, 0x4000, Hash(rom.AsSpan(0, 0x4000)));
        var manifest = new Manifest(1, Path.GetFileName(input), catalog.RomSha256, catalog.TitleId,
            GbcCartridgeHeader.Read(rom), GbcThps3AudioSequencer.DriverBank, GbcThps3AudioSequencer.NativeStateAddress,
            ExportTimingPolicy, ExportSchedulePolicy, updates, eventCount, GbcAudioEventsCommand.ExportStepLimit,
            GbcAudioEventsCommand.ExportEventLimit, GbcAudioEventsCommand.ExportByteLimit,
            new Catalog(driver.Bank, driver.Source, driver.PrimaryTable, driver.SecondaryTable,
                Array.AsReadOnly(primaryCatalog),
                driver.SecondaryEffects, Array.AsReadOnly<GbcThps3AudioCatalog.SourceRange>([fixedSource, driver.Source]), ExportSourceReadPolicy),
            new Selection(music, effect, secondary?.Accepted,
                "Primary0 invokes initialization; it is not a stop command.",
                "Direct native bank3F entry points; the secondary priority gate is applied. Game-level enable/queue/mode switching is outside this export.",
                primaryCatalog[music], effect.HasValue ? driver.SecondaryEffects[effect.Value] : null),
            Metadata(initial), Metadata(requested), Metadata(final), artifacts.ToArray());
        Add("gbc-audio-events-manifest.json", GbcAudioEventsCommand.SerializeBounded(manifest,
            GbcAudioEventsThps3JsonContext.Default.Manifest, GbcAudioEventsCommand.ExportByteLimit - total));
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            sources.RejectAliases(file.Path);
        }

        foreach (var file in files)
        {
            SourceSafeOutputFile.WriteTransactionally(file.Path, sources,
                temporary => File.WriteAllBytes(temporary, file.Bytes), token);
        }

        AnsiConsole.MarkupLine(
            $"Exported [green]{eventCount}[/] untimed THPS3 register events over [green]{updates}[/] explicit driver updates to [green]{Markup.Escape(root)}[/]");
        return 0;

        void Add(string name, byte[] bytes)
        {
            token.ThrowIfCancellationRequested();
            if (bytes.Length > GbcAudioEventsCommand.ExportByteLimit - total)
            {
                throw new InvalidDataException("THPS3 audio export exceeds 32 MiB");
            }

            total += bytes.Length;
            files.Add((destinations[name], bytes));
            artifacts.Add(new Artifact(name, bytes.Length, Hash(bytes)));
        }
    }

    private static StateMetadata Metadata(GbcThps3AudioSequencer.Snapshot state)
    {
        var bytes = state.NativeBytes.ToArray();
        return new StateMetadata(bytes.Length, Hash(bytes), Convert.ToHexStringLower(bytes), state.WriteOrdinal);
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record StateMetadata(int Bytes, string Sha256, string Hex, ulong WriteOrdinal);

    internal sealed record Operation(
        StateMetadata After,
        int SourceReads,
        IReadOnlyList<GbcThps3AudioSequencer.RegisterWrite> Writes);

    internal sealed record Request(
        bool Accepted,
        StateMetadata After,
        int SourceReads,
        IReadOnlyList<GbcThps3AudioSequencer.RegisterWrite> Writes);

    internal sealed record Update(
        int Index,
        StateMetadata After,
        int SourceReads,
        IReadOnlyList<GbcThps3AudioSequencer.RegisterWrite> Writes);

    internal sealed record Events(
        int SchemaVersion,
        string SourceSha256,
        string SchedulePolicy,
        IReadOnlyList<GbcThps3AudioSequencer.RegisterWrite> NativeInitialization,
        Operation PrimarySelection,
        Request? SecondaryRequest,
        IReadOnlyList<Update> Updates);

    internal sealed record Catalog(
        int DriverBank,
        GbcThps3AudioCatalog.SourceRange DriverSource,
        GbcThps3AudioCatalog.SourceRange PrimaryTable,
        GbcThps3AudioCatalog.SourceRange SecondaryTable,
        IReadOnlyList<GbcThps3AudioCatalog.Sequence> PrimarySequences,
        IReadOnlyList<GbcThps3AudioCatalog.SecondaryEffect> SecondaryEffects,
        IReadOnlyList<GbcThps3AudioCatalog.SourceRange> AllowedSourceRanges,
        string SourceReadPolicy);

    internal sealed record Selection(
        int MusicSlot,
        int? EffectSlot,
        bool? EffectAccepted,
        string PrimaryZeroPolicy,
        string RequestPolicy,
        GbcThps3AudioCatalog.Sequence Primary,
        GbcThps3AudioCatalog.SecondaryEffect? Secondary);

    internal sealed record Artifact(string Path, int Bytes, string Sha256);

    internal sealed record Manifest(
        int SchemaVersion,
        string SourceName,
        string SourceSha256,
        string TitleId,
        GbcCartridgeHeader Header,
        int DriverBank,
        int NativeStateAddress,
        string TimingPolicy,
        string SchedulePolicy,
        int Updates,
        int EventCount,
        int MaximumUpdates,
        int MaximumEvents,
        int MaximumOutputBytes,
        Catalog Catalog,
        Selection Selection,
        StateMetadata InitialState,
        StateMetadata RequestedState,
        StateMetadata FinalState,
        IReadOnlyList<Artifact> Artifacts);
}
