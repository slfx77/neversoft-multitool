using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>One explicit THPS1/THPS2 OAM call and physical-memory sprite planes.</summary>
public static class GbcSpriteOamCommand
{
    internal const int ExportByteLimit = 4 * 1024 * 1024;
    internal const string InputPolicy =
        "Explicit mapped C000..DFFF bytes with physical WRAM bank 1 selected, FFFA..FFFE scratch, physical 16 KiB VRAM and 64 raw OBJ palette bytes. Unchanged bytes outside the assembler projection are retained. CPU stack, bank-switch wrapper and clocks are external.";
    internal const string FreshnessPolicy =
        "assembledShadow renders the resulting DE00..DE9F bytes. suppliedHardware, when present, renders only the separate caller-supplied hardware OAM snapshot. No DMA, shadow freshness, background priority, LCD scheduling or palette/upload completion is inferred.";
    internal const string OwnershipPolicy =
        "Initial OAM ownership is unknown. Emissions retain their ordered writes and source owner; final owners describe only slots emitted by this call and not subsequently cleared. Initial mapped-WRAM template files are input snapshots, not an execution-time read trace; ordered writes retain intervening mutations.";

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.input.Help") };
        var wram = Required("--wram", CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.wram.Help"));
        var hram = Required("--hram", CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.hram.Help"));
        var vram = Required("--vram", CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.vram.Help"));
        var palette = Required("--palette", CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.palette.Help"));
        var bank = new Option<int>("--wram-bank") { Required = true, Description = CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.bank.Help") };
        var hardware = new Option<string?>("--hardware-oam") { Description = CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.hardware.Help") };
        var obj = new Option<string?>("--object") { Description = CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.obj.Help") };
        var cursor = new Option<string>("--cursor") { DefaultValueFactory = _ => "0xDE00", Description = CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.cursor.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.output.Help") };
        var command = new Command("gbc-sprite-oam", CliHelp.Get("CLI.Help.GbcSpriteOamCommand.Create.command.Help"));
        command.Arguments.Add(input);
        foreach (var option in new Option[] { wram, hram, vram, palette, bank, hardware, obj, cursor, output })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(wram)!,
            result.GetValue(hram)!, result.GetValue(vram)!, result.GetValue(palette)!, result.GetValue(bank),
            result.GetValue(hardware), result.GetValue(obj), result.GetValue(cursor)!, result.GetValue(output), token));
        });
        return command;

        static Option<string> Required(string name, string description) => new(name) { Required = true, Description = description };
    }

    internal static int Execute(string input, string wramPath, string hramPath, string vramPath, string palettePath,
        int wramBank, string? hardwareOamPath = null, string? objectText = null, string cursorText = "0xDE00",
        string? outputDirectory = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var handles = new List<FileStream>();
        try
        {
            if (wramBank != 1)
            {
                throw new ArgumentOutOfRangeException(nameof(wramBank), "This export requires explicit physical WRAM bank 1");
            }

            var cursor = ParseAddress(cursorText);
            ushort? objectAddress = objectText is null ? null : ParseAddress(objectText);
            using var cartridge = GbcCartridgeInput.Open(input, token,
                static length => length is 1048576 or 2097152);
            if (cartridge.Length is not (1048576 or 2097152))
            {
                throw new InvalidDataException($"Unexpected input size for {Path.GetFileName(input)}");
            }
            var rom = new byte[(int)cartridge.Length];
            cartridge.ReadExactly(rom);
            var wram = Read(wramPath, 8192);
            var hram = Read(hramPath, 5);
            var vram = Read(vramPath, 16384);
            var palette = Read(palettePath, 64);
            var hardware = hardwareOamPath is null ? null : Read(hardwareOamPath, 160);
            var inputs = new[]
            {
                DescribeInput("cartridge", input, rom), DescribeInput("mappedWram", wramPath, wram),
                DescribeInput("assemblyScratch", hramPath, hram), DescribeInput("physicalVram", vramPath, vram),
                DescribeInput("objectPalettes", palettePath, palette)
            }.ToList();
            if (hardware is not null)
            {
                inputs.Add(DescribeInput("suppliedHardwareOam", hardwareOamPath!, hardware));
            }

            var sourcePaths = new[] { input, wramPath, hramPath, vramPath, palettePath, hardwareOamPath }
                .Where(path => path is not null).Select(path => Path.GetFullPath(path!)).ToArray();
            var sources = SourceSafeOutputFile.PrepareSources(CollectSources(sourcePaths, token), token);
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-sprite-oam"));
            var files = new List<(string Path, byte[] Bytes)>();
            var artifacts = new List<Artifact>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sourceRecords = new Dictionary<string, SourceRecord>(StringComparer.Ordinal);
            var total = 0;
            var afterWram = (byte[])wram.Clone();
            var afterHram = (byte[])hram.Clone();
            var draws = new List<Draw>();
            var emissions = new List<Emission>();
            var finalOwners = new Owner?[40];
            Write[] writes;
            int[] contractAddresses;
            int[]? visitedPieceAddresses = null;
            int? visitedObjects = null;
            int visitedPieces;
            ushort? finalCursor = null;
            ushort? returnAddress = null;
            int? stackDelta = null;
            string title, operation, outcome, assemblyPolicy;
            SourceRecord routine;
            if (GbcThps1SpriteCatalog.IsSupported(rom))
            {
                if (objectAddress is not null || cursor != 0xDE00)
                {
                    throw new ArgumentException("THPS1 supports the complete original call with its own DE00 cursor");
                }

                title = "thps1-gbc";
                operation = "original02FBCall";
                assemblyPolicy = "Original bank 2:4000 producer, CGB hardware-mode 11. First-pool capacity returns through saved C027 with SP delta -2; second-pool exhaustion returns normally. Camera adjustment precedes visibility and tail clearing changes only Y bytes.";
                var catalog = GbcThps1SpriteCatalog.Load(rom, token);
                contractAddresses = GbcThps1OamAssembler.StateSegments.SelectMany(segment =>
                    Enumerable.Range(segment.Address, segment.Bytes)).ToArray();
                var result = GbcThps1OamAssembler.Assemble(catalog, Project(wram, hram, contractAddresses), token: token);
                var after = result.State.CopyNativeControl();
                for (var index = 0; index < contractAddresses.Length; index++)
                {
                    var address = contractAddresses[index];
                    if (address >= 0xFFFA) afterHram[address - 0xFFFA] = after[index];
                    else afterWram[address - 0xC000] = after[index];
                }

                writes = result.NativeWrites.Select(write => new Write(write.InstructionAddress, write.Address, write.Value)).ToArray();
                visitedObjects = result.ObjectVisits;
                visitedPieces = result.PieceRecords;
                outcome = result.Outcome.ToString();
                returnAddress = result.NativeReturnAddress;
                stackDelta = result.StackPointerDelta;
                routine = RomSource(2, 0x4000, 0x16F);
                foreach (var visit in result.Frames)
                {
                    var group = catalog.Groups[visit.GroupIndex];
                    draws.Add(new Draw(visit.ObjectAddress, visit.GroupIndex, visit.Frame.Index,
                        RomSource(group.RootPointer.Bank, group.RootPointer.Address, group.RootPointer.Bytes),
                        RomSource(visit.Frame.Pointer.Bank, visit.Frame.Pointer.Address, visit.Frame.Pointer.Bytes),
                        RomSource(visit.Frame.Template.Source.Bank, visit.Frame.Template.Source.Address, visit.Frame.Template.Source.Bytes),
                        visit.Frame.Template.Pieces.Count));
                }

                foreach (var piece in result.Pieces)
                {
                    var owner = new Owner(piece.ObjectAddress, piece.GroupIndex, piece.FrameIndex,
                        piece.FrameSource.Address, piece.PieceIndex, piece.SourceAddress, "rom");
                    var writeIndex = Array.FindIndex(writes, write => write.InstructionAddress == 0x4149 &&
                        write.Address == piece.DestinationAddress);
                    emissions.Add(new Emission(piece.OamIndex, writeIndex, owner, piece.Y, piece.X, piece.Tile, piece.Attributes));
                    finalOwners[piece.OamIndex] = owner;
                }
            }
            else if (GbcThps2SpriteCatalog.IsSupported(rom))
            {
                title = "thps2-gbc";
                operation = objectAddress is null ? "originalBank8Batch" : "originalBank8DrawHelper";
                assemblyPolicy = GbcThps2OamAssembler.AssemblyPolicy;
                var catalog = GbcThps2SpriteCatalog.Load(rom, token);
                var assembler = GbcThps2OamAssembler.Restore(catalog, wram, hram, 1);
                var result = objectAddress is null
                    ? assembler.AdvanceCall(cursor, token: token)
                    : assembler.DrawObject(objectAddress.Value, cursor, token: token);
                afterWram = result.State.CopyWram();
                afterHram = result.State.CopyHram();
                contractAddresses = GbcThps2OamAssembler.NativeAddresses.ToArray();
                writes = result.OrderedWrites.Select(write => new Write(write.InstructionAddress, write.Address, write.Value)).ToArray();
                visitedPieceAddresses = result.PieceVisits.Select(address => (int)address).ToArray();
                visitedPieces = visitedPieceAddresses.Length;
                finalCursor = result.PieceCursor;
                outcome = "CompletedBoundedCall";
                routine = RomSource(8, 0x4000, 0x1C7);
                foreach (var address in result.ObjectVisits)
                {
                    var at = address - 0xC000;
                    var kind = wram[at] & 31;
                    var frameIndex = (wram[at + 3] + wram[at + 4]) & 127;
                    var table = catalog.TemplateTables[kind];
                    var frame = table.References[frameIndex];
                    var template = frame.Template is { } owned
                        ? RomSource(owned.Source.Bank, owned.Source.Address, owned.Source.Bytes)
                        : RuntimeSource(frame.Address);
                    draws.Add(new Draw(address, kind, frameIndex,
                        RomSource(table.RootPointer.Bank, table.RootPointer.Address, table.RootPointer.Bytes),
                        RomSource(frame.Pointer.Bank, frame.Pointer.Address, frame.Pointer.Bytes), template,
                        frame.Template?.Pieces.Count ?? wram[frame.Address - 0xC000]));
                }

                var emissionIndex = 0;
                for (var index = 0; index < writes.Length; index++)
                {
                    if (writes[index].InstructionAddress != 0x41A1) continue;
                    var emitted = result.EmittedPieces[emissionIndex++];
                    emissions.Add(new Emission(emitted.OamIndex, index, DescribeOwner(emitted.Owner),
                        writes[index].Value, writes[index + 1].Value, writes[index + 2].Value, writes[index + 3].Value));
                }

                finalOwners = result.State.OamOwners.Select(owner => owner is null ? null : DescribeOwner(owner)).ToArray();
            }
            else
            {
                throw new InvalidDataException("OAM export requires an exact supported THPS1 or THPS2 cartridge");
            }

            var before = State("before", wram, hram, contractAddresses);
            var afterState = State("after", afterWram, afterHram, contractAddresses);
            Add("physical-vram.bin", "physicalVram", vram);
            Add("object-palette.bin", "rawObjectPalettes", palette);
            var rasters = new List<Raster> { Render("assembledShadow", afterWram.AsSpan(0x1E00, 160).ToArray()) };
            if (hardware is not null)
            {
                Add("supplied-hardware-oam.bin", "suppliedHardwareOam", hardware);
                rasters.Add(Render("suppliedHardware", hardware));
            }

            var manifest = new Manifest(1, title, Path.GetFileName(input), Hash(rom), GbcCartridgeHeader.Read(rom),
                InputPolicy, assemblyPolicy, FreshnessPolicy, OwnershipPolicy, GbcSpritePlane.Policy, wramBank,
                operation, objectAddress, cursor, outcome, returnAddress, stackDelta, finalCursor,
                visitedObjects, visitedPieces, visitedPieceAddresses, routine, inputs, contractAddresses,
                before, afterState, writes, draws, emissions, finalOwners, rasters, ExportByteLimit, artifacts.ToArray());
            Add("gbc-sprite-oam-manifest.json", "manifest", GbcAudioEventsCommand.SerializeBounded(manifest,
                GbcSpriteOamJsonContext.Default.Manifest, ExportByteLimit - total));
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

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcSpriteOam.Completed", emissions.Count, rasters.Count, Markup.Escape(root), Markup.Escape(outcome)));
            return 0;

            Artifact Add(string name, string kind, byte[] bytes)
            {
                token.ThrowIfCancellationRequested();
                var path = ArchiveExtractionPath.GetContainedPath(root, name, "GBC sprite OAM");
                if (!names.Add(name) || Directory.Exists(path))
                    throw new InvalidDataException("Duplicate or directory OAM output destination");
                for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                {
                    if (File.Exists(parent)) throw new InvalidDataException("OAM output ancestor is a file");
                }
                sources.RejectAliases(path);
                if (bytes.Length > ExportByteLimit - total) throw new InvalidDataException("OAM export exceeds 4 MiB");
                total += bytes.Length;
                files.Add((path, bytes));
                var artifact = new Artifact(name, kind, bytes.Length, Hash(bytes));
                if (kind != "manifest") artifacts.Add(artifact);
                return artifact;
            }

            SourceRecord RomSource(int bank, int address, int bytes)
            {
                var key = $"rom-{bank:x2}-{address:x4}-{bytes}";
                if (sourceRecords.TryGetValue(key, out var existing)) return existing;
                var offset = bank == 0 ? address : bank * 0x4000 + address - 0x4000;
                var artifact = Add($"sources/{key}.bin", "originalRomSource", rom.AsSpan(offset, bytes).ToArray());
                var source = new SourceRecord("rom", bank, address, offset, artifact);
                sourceRecords.Add(key, source);
                return source;
            }

            SourceRecord RuntimeSource(int address)
            {
                var key = $"mapped-wram-before-{address:x4}";
                if (sourceRecords.TryGetValue(key, out var existing)) return existing;
                var offset = address - 0xC000;
                var artifact = Add($"sources/{key}.bin", "initialRuntimeTemplateSnapshot",
                    wram.AsSpan(offset, 1 + wram[offset] * 5).ToArray());
                var source = new SourceRecord("initialMappedWramSnapshot", address < 0xD000 ? 0 : 1, address, offset, artifact);
                sourceRecords.Add(key, source);
                return source;
            }

            StateRecord State(string label, byte[] mapped, byte[] scratch, int[] addresses)
            {
                var projected = Project(mapped, scratch, addresses);
                return new StateRecord(Add($"{label}-wram.bin", "mappedWram", mapped),
                    Add($"{label}-hram.bin", "assemblyScratch", scratch),
                    Add($"{label}-shadow-oam.bin", "shadowOam", mapped.AsSpan(0x1E00, 160).ToArray()),
                    Convert.ToHexStringLower(projected), Hash(projected));
            }

            Raster Render(string label, byte[] oam)
            {
                var image = GbcSpritePlane.Render(oam, vram, palette, token);
                var rgba = new byte[160 * 144 * 4];
                image.Pixels.Span.CopyTo(rgba);
                var png = ImageWriter.WritePngToMemory(160, 144, rgba);
                return new Raster(label, 160, 144, Hash(oam), Hash(rgba), Add($"{label}.png", label, png));
            }

            byte[] Read(string path, params int[] sizes)
            {
                token.ThrowIfCancellationRequested();
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                handles.Add(stream);
                if (!sizes.Any(size => size == stream.Length)) throw new InvalidDataException($"Unexpected input size for {Path.GetFileName(path)}");
                var bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                token.ThrowIfCancellationRequested();
                return bytes;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
                                       UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
        finally
        {
            foreach (var handle in handles) handle.Dispose();
        }
    }

    private static IEnumerable<string> CollectSources(IEnumerable<string> inputs, CancellationToken token)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        long total = 0;
        foreach (var directory in inputs.Select(path => Path.GetDirectoryName(path)!).Distinct(seen.Comparer))
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(path)) continue;
            total += new FileInfo(path).Length;
            if (seen.Count > 4096 || total > 128 * 1024 * 1024)
                throw new InvalidDataException("OAM adjacent source inventory exceeds its bound");
            yield return path;
        }
    }

    private static byte[] Project(byte[] wram, byte[] hram, int[] addresses) => addresses.Select(address =>
        address >= 0xFFFA ? hram[address - 0xFFFA] : wram[address - 0xC000]).ToArray();
    private static InputFile DescribeInput(string role, string path, byte[] bytes) => new(role, Path.GetFileName(path), bytes.Length, Hash(bytes));
    private static Owner DescribeOwner(GbcThps2OamAssembler.PieceOwner owner) => new(owner.ObjectAddress,
        owner.Kind, owner.FrameIndex, owner.FrameAddress, owner.PieceIndex, owner.PieceAddress,
        owner.RuntimeTemplate ? "mappedWramAtExecution" : "rom");
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static ushort ParseAddress(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var value = text.Trim();
        var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return ushort.TryParse(hex ? value.AsSpan(2) : value.AsSpan(), hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
            CultureInfo.InvariantCulture, out var address) ? address : throw new ArgumentException("Address must be 16-bit decimal or 0x-prefixed hexadecimal");
    }

    internal sealed record InputFile(string Role, string Name, int Bytes, string Sha256);
    internal sealed record Artifact(string Path, string Kind, int Bytes, string Sha256);
    internal sealed record SourceRecord(string Storage, int Bank, int Address, int StorageOffset, Artifact Artifact);
    internal sealed record StateRecord(Artifact Wram, Artifact Hram, Artifact ShadowOam, string ContractHex, string ContractSha256);
    internal sealed record Write(ushort InstructionAddress, ushort Address, byte Value);
    internal sealed record Owner(ushort ObjectAddress, int Group, int FrameIndex, ushort FrameAddress, int PieceIndex, ushort PieceAddress, string Storage);
    internal sealed record Emission(int OamIndex, int WriteOrdinal, Owner Owner, byte Y, byte X, byte Tile, byte Attributes);
    internal sealed record Draw(ushort ObjectAddress, int Group, int FrameIndex, SourceRecord RootPointer, SourceRecord FramePointer,
        SourceRecord Template, int DeclaredPieceCount);
    internal sealed record Raster(string Label, int Width, int Height, string OamSha256, string RgbaSha256, Artifact Artifact);
    internal sealed record Manifest(int SchemaVersion, string TitleId, string SourceName, string SourceSha256, GbcCartridgeHeader Header,
        string InputPolicy, string AssemblyPolicy, string FreshnessPolicy, string OwnershipPolicy, string RasterPolicy, int WramBank,
        string Operation, ushort? ObjectAddress, ushort InitialCursor, string Outcome, ushort? NativeReturnAddress, int? StackPointerDelta,
        ushort? PieceCursorBeforeTail, int? VisitedObjectCount, int VisitedPieceCount, int[]? VisitedPieceAddresses, SourceRecord Routine,
        IReadOnlyList<InputFile> Inputs, int[] ContractAddresses, StateRecord Before, StateRecord After, IReadOnlyList<Write> OrderedWrites,
        IReadOnlyList<Draw> Draws, IReadOnlyList<Emission> Emissions, IReadOnlyList<Owner?> FinalOamOwners, IReadOnlyList<Raster> Rasters,
        int MaximumOutputBytes, IReadOnlyList<Artifact> Artifacts);
}
