using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using Spectre.Console;
using AudioProgram = NeversoftMultitool.Core.Formats.Gbc.GbcThps3AudioProgram;

namespace NeversoftMultitool.CLI;

/// <summary>Exports an explicit restored THPS3 game audio operation list.</summary>
public static partial class GbcAudioProgramCommand
{
    internal const int OperationLimit = 3600;
    internal const int EventLimit = 65536;
    internal const int InputByteLimit = 1024 * 1024;
    internal const int ExportByteLimit = 32 * 1024 * 1024;
    internal const string ExecutionPolicy =
        "Each declared operation runs once in order against all154 restored bytes and its explicit NR51/IE/IF inputs. There is no implicit initialization, drain, update, hardware carry, timer service, frame/cycle duration, APU or PCM. DI/EI are untimed actions ordered against emitted writes.";
    internal const string StatePolicy =
        "154 bytes: driver C400..C46E (111), then wrapper C974..C99E (43). Mode changes carry the full driver state. No cold default is supplied. The proven bank3D DEC at pointer0000 emits a separate cartridge-control write without changing ROM. Other unowned pointers and malformed dispatch ownership reject before publication. EventCount and write ordinals include both register/mapper and cartridge-control collections.";
    internal const string SourcePolicy =
        "Catalog tables have exact source extents. Allowed immutable ranges are readable inputs, not consumed or exclusive asset extents. Operation results omit semantic fetch counts; they are not a native memory-read trace.";
    internal const string TimerExecutionPolicy =
        "Each declared operation runs once in order against all154 restored bytes and its explicit NR51/IE/IF inputs. Timer operations additionally require literal FF8B shadow and every STAT read, consumed exactly through both polling loops. There is no implicit initialization, drain, update, hardware carry, timer service, frame/cycle duration, APU or PCM. DI/EI are untimed actions ordered against all emitted writes; RETI is an unexecuted source return boundary.";
    internal const string TimerStatePolicy =
        " Timer input bankShadow is explicit FF8B, separate from the program's actual mapped bank. Active services restore the saved shadow via mapper2150; disabled/exhausted services preserve both. All27/28 active timer writes count toward the global bus ordinal. Source EI0998 and the before-RETI boundary do not establish an interrupt schedule.";
    private static readonly string[] OutputNames =
    [
        "initial-state.bin", "final-state.bin", "operations-input.json", "gbc-audio-program.json",
        "gbc-audio-program-manifest.json", "sources/game-selectors.bin", "sources/bank3d-primary.bin",
        "sources/bank3d-secondary.bin", "sources/bank3f-primary.bin", "sources/bank3f-secondary.bin",
        "sources/stream-descriptors.bin"
    ];

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcAudioProgramCommand.Create.input.Help") };
        var state = new Option<string>("--state") { Required = true, Description = CliHelp.Get("CLI.Help.GbcAudioProgramCommand.Create.state.Help") };
        var bank = new Option<string>("--mapped-bank") { Required = true, Description = CliHelp.Get("CLI.Help.GbcAudioProgramCommand.Create.bank.Help") };
        var operations = new Option<string>("--operations") { Required = true, Description = CliHelp.Get("CLI.Help.GbcAudioProgramCommand.Create.operations.Help") };
        var ordinal = new Option<ulong>("--write-ordinal") { DefaultValueFactory = _ => 0, Description = CliHelp.Get("CLI.Help.GbcAudioProgramCommand.Create.ordinal.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.GbcAudioProgramCommand.Create.output.Help") };
        var command = new Command("gbc-audio-program", CliHelp.Get("CLI.Help.GbcAudioProgramCommand.Create.command.Help"));
        command.Arguments.Add(input);
        foreach (var option in new Option[] { state, bank, operations, ordinal, output })
        {
            command.Options.Add(option);
        }
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(state)!,
            result.GetValue(bank)!, result.GetValue(operations)!, result.GetValue(ordinal), result.GetValue(output), token));
        });
        return command;
    }

    internal static int Execute(string input, string statePath, string mappedBankText, string operationsPath,
        ulong writeOrdinal = 0, string? outputDirectory = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var handles = new List<FileStream>();
        try
        {
            var mappedBank = ParseBank(mappedBankText);
            using var cartridge = GbcCartridgeInput.Open(input, token,
                static length => length == GbcThps3AudioCatalog.SupportedRomBytes);
            if (cartridge.Length != GbcThps3AudioCatalog.SupportedRomBytes)
            {
                throw new InvalidDataException($"Unexpected input size for {Path.GetFileName(input)}");
            }
            var rom = new byte[(int)cartridge.Length];
            cartridge.ReadExactly(rom);
            var state = Read(statePath, AudioProgram.NativeStateBytes, AudioProgram.NativeStateBytes);
            var requestBytes = Read(operationsPath, 1, InputByteLimit);
            var requests = ParseOperations(requestBytes);
            var hasTimer = requests.Any(request => request.Operation == "timer");
            var executionPolicy = hasTimer ? TimerExecutionPolicy : ExecutionPolicy;
            var catalog = GbcThps3AudioCatalog.Load(rom, token);
            var inputPaths = new[] { input, statePath, operationsPath }.Select(Path.GetFullPath).ToArray();
            var sources = SourceSafeOutputFile.PrepareSources(CollectSources(inputPaths, token), token);
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-audio-program"));
            var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in OutputNames)
            {
                token.ThrowIfCancellationRequested();
                var path = ArchiveExtractionPath.GetContainedPath(root, name, "GBC audio program");
                if (!destinations.TryAdd(name, path) || Directory.Exists(path))
                {
                    throw new InvalidDataException("Duplicate or directory audio-program destination");
                }
                for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                {
                    if (File.Exists(parent))
                    {
                        throw new InvalidDataException("Audio-program destination ancestor is a file");
                    }
                }
                sources.RejectAliases(path);
            }

            var program = AudioProgram.Restore(catalog, state, mappedBank, writeOrdinal);
            var initial = program.CaptureState();
            var rows = new List<Operation>(requests.Count);
            var eventCount = 0;
            foreach (var request in requests)
            {
                token.ThrowIfCancellationRequested();
                var before = program.CaptureState();
                var result = Invoke(program, request, new AudioProgram.ExecutionBounds(
                    MaxHardwareWrites: Math.Max(1, EventLimit - eventCount)), token);
                eventCount = checked(eventCount + result.Writes.Count + result.CartridgeControlWrites.Count);
                if (eventCount > EventLimit)
                {
                    throw new InvalidDataException("Audio program exceeds 65,536 emitted writes");
                }
                rows.Add(new Operation(rows.Count, request, Metadata(before), Metadata(result.State), result.Hardware,
                    result.Selection, result.Appends, result.Writes, result.CartridgeControlWrites, result.InterruptActions,
                    result.DriverCalls.Select(call => new DriverCall(call.Index, call.Bank, call.Entry, call.Selector,
                        Metadata(call.Before), Metadata(call.After), call.HardwareBefore, call.HardwareAfter,
                        call.Accepted, call.StreamRequests)).ToArray()) { Timer = result.Timer });
            }
            var final = program.CaptureState();
            var materialized = new List<(string Path, byte[] Bytes)>();
            var artifacts = new List<Artifact>();
            var sourceArtifacts = new List<SourceArtifact>();
            var total = 0;
            Add("initial-state.bin", "restoredState", initial.NativeBytes.ToArray());
            Add("final-state.bin", "resultingState", final.NativeBytes.ToArray());
            Add("operations-input.json", "originalOperationsInput", requestBytes);
            Source("gameSelectors", "sources/game-selectors.bin", catalog.GameSelectorTable, catalog.ReadGameSelectorTable());
            foreach (var driver in catalog.Drivers)
            {
                var prefix = driver.Bank == 0x3D ? "bank3d" : "bank3f";
                Source(prefix + "Primary", $"sources/{prefix}-primary.bin", driver.PrimaryTable, catalog.ReadPrimaryTable(driver.Bank));
                Source(prefix + "Secondary", $"sources/{prefix}-secondary.bin", driver.SecondaryTable, catalog.ReadSecondaryTable(driver.Bank));
            }
            Source("streamDescriptors", "sources/stream-descriptors.bin", catalog.StreamDescriptorTable, catalog.ReadStreamDescriptorTable());
            Add("gbc-audio-program.json", "operationResults", GbcAudioEventsCommand.SerializeBounded(
                new Events(1, catalog.RomSha256, executionPolicy, rows), GbcAudioProgramJsonContext.Default.Events,
                ExportByteLimit - total));
            var inputs = new[]
            {
                Input("cartridge", input, rom), Input("restoredState", statePath, state),
                Input("operations", operationsPath, requestBytes)
            };
            var allowed = hasTimer
                ? new[] { RomRange(0), RomRange(0x3D), RomRange(0x3E), RomRange(0x3F) }
                : new[] { RomRange(0), RomRange(0x3D), RomRange(0x3F) };
            var manifest = new Manifest(1, catalog.RomSha256, catalog.TitleId, GbcCartridgeHeader.Read(rom),
                inputs, executionPolicy, hasTimer ? StatePolicy + TimerStatePolicy : StatePolicy, SourcePolicy,
                [new StateSegment(0, 0xC400, 111), new StateSegment(111, 0xC974, 43)],
                requests.Count, eventCount, OperationLimit, EventLimit, InputByteLimit, ExportByteLimit,
                Metadata(initial), Metadata(final),
                new Catalog(catalog.GameSelectors, catalog.Drivers, catalog.Streams, allowed, sourceArtifacts),
                artifacts.ToArray());
            Add("gbc-audio-program-manifest.json", "manifest", GbcAudioEventsCommand.SerializeBounded(manifest,
                GbcAudioProgramJsonContext.Default.Manifest, ExportByteLimit - total), false);
            // Every operation, fixed destination and serialization bound is checked before first publication.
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
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcAudioProgram.Completed", requests.Count, eventCount, Markup.Escape(root)));
            return 0;

            byte[] Read(string path, int minimum, int maximum)
            {
                token.ThrowIfCancellationRequested();
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                handles.Add(stream);
                if (stream.Length < minimum || stream.Length > maximum)
                {
                    throw new InvalidDataException($"Unexpected input size for {Path.GetFileName(path)}");
                }
                var raw = new byte[(int)stream.Length];
                stream.ReadExactly(raw);
                return raw;
            }

            Artifact Add(string name, string kind, byte[] bytes, bool indexed = true)
            {
                token.ThrowIfCancellationRequested();
                if (bytes.Length > ExportByteLimit - total)
                {
                    throw new InvalidDataException("Audio-program export exceeds 32 MiB");
                }
                total += bytes.Length;
                materialized.Add((destinations[name], bytes));
                var artifact = new Artifact(name, kind, bytes.Length, Hash(bytes));
                if (indexed)
                {
                    artifacts.Add(artifact);
                }
                return artifact;
            }

            void Source(string role, string name, GbcThps3AudioCatalog.SourceRange range, byte[] bytes)
            {
                sourceArtifacts.Add(new SourceArtifact(role, range, Add(name, "originalCatalogTable", bytes)));
            }

            GbcThps3AudioCatalog.SourceRange RomRange(int bank)
            {
                var offset = bank * 0x4000;
                return new GbcThps3AudioCatalog.SourceRange(bank, bank == 0 ? 0 : 0x4000,
                    offset, 0x4000, Hash(rom.AsSpan(offset, 0x4000)));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
                                       UnauthorizedAccessException or NotSupportedException or OverflowException or JsonException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
        finally
        {
            foreach (var handle in handles)
            {
                handle.Dispose();
            }
        }
    }

    private static AudioProgram.OperationResult Invoke(AudioProgram program, OperationInput request,
        AudioProgram.ExecutionBounds bounds, CancellationToken token)
    {
        return request.Operation switch
        {
            "initialize" => program.Initialize(request.Hardware, bounds, token),
            "resetQueue" => program.ResetQueuedRequests(request.Hardware, bounds, token),
            "append" => program.AppendRequest(request.Command!.Value, request.Value!.Value, request.Hardware, bounds, token),
            "select" => program.SelectGameSound(request.Selector!.Value, request.Hardware, bounds, token),
            "stop" => program.EnqueueStop(request.Hardware, bounds, token),
            "pause" => program.EnqueuePause(request.Hardware, bounds, token),
            "resume" => program.EnqueueResume(request.Hardware, bounds, token),
            "switch" => program.SwitchDriver(request.Mode!.Value, request.Hardware, bounds, token),
            "drain" => program.ProcessQueuedRequests(request.Hardware, bounds, token),
            "timer" => program.ServiceTimer(request.BankShadow!.Value, request.StatReadValues!, request.Hardware,
                new AudioProgram.TimerExecutionBounds(MaxHardwareWrites: bounds.MaxHardwareWrites), token),
            _ => throw new InvalidDataException("Unknown explicit audio operation")
        };
    }

    private static int ParseBank(string value)
    {
        var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!int.TryParse(hex ? value[2..] : value, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out var bank) || (uint)bank >= 64)
        {
            throw new ArgumentException("Mapped bank must be 0..63, decimal or 0x-prefixed hexadecimal");
        }
        return bank;
    }

    private static IEnumerable<string> CollectSources(IEnumerable<string> inputs, CancellationToken token)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        long total = 0;
        foreach (var directory in inputs.Select(path => Path.GetDirectoryName(path)!).Distinct(seen.Comparer))
        {
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                if (!seen.Add(path))
                {
                    continue;
                }
                total += new FileInfo(path).Length;
                if (seen.Count > 4096 || total > 128 * 1024 * 1024)
                {
                    throw new InvalidDataException("Audio-program adjacent source inventory exceeds its bound");
                }
                yield return path;
            }
        }
    }

    private static StateMetadata Metadata(AudioProgram.Snapshot state)
    {
        var bytes = state.NativeBytes.ToArray();
        return new StateMetadata(bytes.Length, Hash(bytes), Convert.ToHexStringLower(bytes), state.MappedBank, state.WriteOrdinal);
    }
    private static InputFile Input(string role, string path, byte[] bytes) => new(role, Path.GetFileName(path), bytes.Length, Hash(bytes));
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal sealed record OperationInput(string Operation, AudioProgram.HardwareInputs Hardware,
        byte? Command = null, byte? Value = null, int? Selector = null, AudioProgram.DriverMode? Mode = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] byte? BankShadow = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<byte>? StatReadValues = null);
    internal sealed record StateMetadata(int Bytes, string Sha256, string Hex, int MappedBank, ulong WriteOrdinal);
    internal sealed record StateSegment(int Offset, int Address, int Bytes);
    internal sealed record InputFile(string Role, string Name, int Bytes, string Sha256);
    internal sealed record Artifact(string Path, string Kind, int Bytes, string Sha256);
    internal sealed record SourceArtifact(string Role, GbcThps3AudioCatalog.SourceRange Source, Artifact Artifact);
    internal sealed record DriverCall(int Index, int Bank, ushort Entry, int? Selector, StateMetadata Before,
        StateMetadata After, AudioProgram.HardwareInputs HardwareBefore, AudioProgram.HardwareInputs HardwareAfter,
        bool? Accepted, IReadOnlyList<GbcThps3Bank3DAudioSequencer.StreamRequest> StreamRequests);
    internal sealed record Operation(int Index, OperationInput Input, StateMetadata Before, StateMetadata After,
        AudioProgram.HardwareInputs HardwareAfter, AudioProgram.SelectionDisposition? Selection,
        IReadOnlyList<AudioProgram.QueueAppend> Appends, IReadOnlyList<AudioProgram.RegisterWrite> Writes,
        IReadOnlyList<AudioProgram.CartridgeControlWrite> CartridgeControlWrites,
        IReadOnlyList<AudioProgram.InterruptAction> InterruptActions, IReadOnlyList<DriverCall> DriverCalls)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public AudioProgram.TimerDetails? Timer { get; init; }
    }
    internal sealed record Events(int SchemaVersion, string SourceSha256, string ExecutionPolicy, IReadOnlyList<Operation> Operations);
    internal sealed record Catalog(IReadOnlyList<GbcThps3AudioCatalog.GameSelector> GameSelectors,
        IReadOnlyList<GbcThps3AudioCatalog.Driver> Drivers, IReadOnlyList<GbcThps3AudioCatalog.WaveStream> Streams,
        IReadOnlyList<GbcThps3AudioCatalog.SourceRange> AllowedImmutableRanges, IReadOnlyList<SourceArtifact> SourceArtifacts);
    internal sealed record Manifest(int SchemaVersion, string SourceSha256, string TitleId, GbcCartridgeHeader Header,
        IReadOnlyList<InputFile> Inputs, string ExecutionPolicy, string StatePolicy, string SourcePolicy,
        IReadOnlyList<StateSegment> StateSegments, int Operations, int EventCount, int MaximumOperations,
        int MaximumEvents, int MaximumOperationsInputBytes, int MaximumOutputBytes, StateMetadata InitialState,
        StateMetadata FinalState, Catalog Catalog, IReadOnlyList<Artifact> Artifacts);
}
