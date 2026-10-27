using System.Buffers.Binary;
using System.CommandLine;
using System.Security.Cryptography;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Spectre.Console;
using Copies = NeversoftMultitool.Core.Formats.Gbc.GbcThps3MapCopyCatalog;

namespace NeversoftMultitool.CLI;

/// <summary>Exports authored THPS3 map-copy records and their isolated effects on initial source maps.</summary>
public static class GbcMapCopiesCommand
{
    internal const int ContextCount = 21;
    internal const int ExportByteLimit = 32 * 1024 * 1024;
    internal const string Scope =
        "Contexts 0..19 each apply one authored map-copy record to its level's initial source maps. Context 20 applies the 53 source-generated level-2 descriptors in order. These are isolated source-map previews; trigger satisfaction, task allocation, scheduler timing, live sprites and palette effects are not inferred.";
    internal const string StatePolicy =
        "Initial WRAM is a source projection: decoded map banks 2..7, authored width at C9AB/C9AC and level at C9B3; other bytes are zero. It is not a restored game state. Each generated step explicitly installs its ten descriptor bytes at C9D2 before the copy; preparation is separate from the copier's map writes.";

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcMapCopiesCommand.Create.input.Help") };
        var context = new Option<int?>("--context") { Description = CliHelp.Get("CLI.Help.GbcMapCopiesCommand.Create.context.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.GbcMapCopiesCommand.Create.output.Help") };
        var command = new Command("gbc-map-copies", CliHelp.Get("CLI.Help.GbcMapCopiesCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(context);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(context),
            result.GetValue(output), token));
        });
        return command;
    }

    internal static int Execute(string input, int? context = null, string? outputDirectory = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (context is < 0 or >= ContextCount) throw new ArgumentOutOfRangeException(nameof(context));
            input = Path.GetFullPath(input);
            using var handle = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (handle.Length != 1048576) throw new InvalidDataException("Unsupported map-copy cartridge extent");
            var rom = new byte[(int)handle.Length];
            handle.ReadExactly(rom);
            var copies = Copies.Load(rom, token);
            var levels = GbcThps3LevelCatalog.Load(rom, token);
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-map-copies"));
            var protection = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            var files = new List<(string Path, byte[] Bytes)>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var artifacts = new List<Artifact>();
            var sources = new List<SourceFile>();
            var sourceByRange = new Dictionary<(int Offset, int Bytes), SourceFile>();
            var levelOwners = new Dictionary<int, LevelOwner>();
            var contexts = new List<Context>();
            var totalBytes = 0;
            foreach (var source in copies.Sources)
            {
                Source(source.Bank, source.Address, source.RomOffset, copies.ReadSource(source), source.Sha256);
            }
            var collisionMasks = LevelSource(levels.CollisionMasks, levels.ReadCollisionMasks());
            var collisionPalette = LevelSource(levels.CollisionDiagnosticPalette, levels.ReadCollisionDiagnosticPalette());

            foreach (var index in Enumerable.Range(context ?? 0, context is null ? ContextCount : 1))
            {
                token.ThrowIfCancellationRequested();
                var generated = index == 20;
                var levelIndex = generated ? 2 : copies.Descriptors[index].LevelIndex;
                var level = levels.Levels[levelIndex];
                if (!levelOwners.ContainsKey(levelIndex))
                {
                    var streams = level.Streams.Select(stream => new StreamFile(stream.Slot,
                        Source(stream.Bank, stream.Address, stream.RomOffset,
                            levels.ReadStoredStream(levelIndex, stream.Slot), stream.StoredSha256))).ToArray();
                    var descriptorBytes = levels.ReadDescriptor(levelIndex);
                    var setupBytes = levels.ReadSetup(levelIndex);
                    var setupBank = level.Setup.RomOffset / 16384;
                    levelOwners.Add(levelIndex, new LevelOwner(level,
                        Source(0, level.DescriptorOffset, level.DescriptorOffset, descriptorBytes, Hash(descriptorBytes)),
                        LevelSource(level.NameSource, rom.AsSpan(level.NameSource.RomOffset, level.NameSource.Bytes).ToArray()),
                        LevelSource(level.Palette, levels.ReadPalette(levelIndex)),
                        LevelSource(level.VisualDictionary.Source, levels.ReadVisualDictionary(levelIndex)),
                        LevelSource(level.CollisionDictionary.Source, levels.ReadCollisionDictionary(levelIndex)),
                        Source(setupBank, level.Setup.RomOffset % 16384 + (setupBank == 0 ? 0 : 0x4000),
                            level.Setup.RomOffset, setupBytes, Hash(setupBytes)), streams));
                }
                var prefix = $"context_{index:D2}";
                var initial = copies.CreateInitialWram(levelIndex, token);
                var state = (byte[])initial.Clone();
                var steps = new List<Step>();
                var descriptors = new List<byte>();
                foreach (var ordinal in Enumerable.Range(0, generated ? copies.GeneratedDescriptors.Count : 1))
                {
                    token.ThrowIfCancellationRequested();
                    var raw = Convert.FromHexString(generated
                        ? copies.GeneratedDescriptors[ordinal].RawHex : copies.Descriptors[index].RawHex);
                    descriptors.AddRange(raw);
                    if (generated) raw.CopyTo(state, 0x9D2);
                    var before = Hash(state);
                    var result = generated
                        ? copies.ApplyGeneratedDescriptor(ordinal, state, token: token)
                        : copies.ApplyDescriptor(index, state, token: token);
                    state = result.ReadWram();
                    steps.Add(new Step(ordinal, generated ? 0xC9D2 : copies.Descriptors[index].Source.Address,
                        Convert.ToHexStringLower(raw), generated, result.CellCount, before, Hash(state),
                        result.InitialWramBank, result.FinalWramBank, result.StackPointerDelta,
                        result.ReturnedRegisters, result.Actions));
                }

                var visual = Copies.ReadVisualMap(state, (ushort)level.WidthMetatiles, (ushort)level.HeightMetatiles);
                var collision = Copies.ReadCollisionMap(state, (ushort)level.WidthMetatiles, (ushort)level.HeightMetatiles);
                Add(prefix + "/initial-wram.bin", "authoredMapProjection", initial);
                Add(prefix + "/resulting-wram.bin", "resultingMapProjection", state);
                Add(prefix + "/descriptors.bin", generated ? "sourceGeneratedDescriptors" : "authoredDescriptor", descriptors.ToArray());
                Add(prefix + "/initial-visual-map-u16le.bin", "initialLogicalVisualMap", Words(levels.ReadVisualMap(levelIndex)));
                Add(prefix + "/initial-collision-map-u8.bin", "initialLogicalCollisionMap", levels.ReadCollisionMap(levelIndex));
                Add(prefix + "/visual-map-u16le.bin", "resultingLogicalVisualMap", Words(visual));
                Add(prefix + "/collision-map-u8.bin", "resultingLogicalCollisionMap", collision);
                using var background = levels.RenderBackgroundFromMap(levelIndex, visual, token);
                using var diagnostic = levels.RenderCollisionDiagnosticFromMap(levelIndex, collision, token);
                var rasters = new[]
                {
                    Raster(prefix + "/background.png", "resultingBackground", background),
                    Raster(prefix + "/collision-diagnostic.png", "resultingCollisionDiagnostic", diagnostic)
                };
                contexts.Add(new Context(index, levelIndex, level.Name,
                    generated ? "generatedDescriptorSequence" : "authoredDescriptor", level.WidthMetatiles,
                    level.HeightMetatiles, prefix, Hash(initial), Hash(state), steps.AsReadOnly(), rasters));
            }

            var manifest = new Manifest(1, "thps3-gbc", Path.GetFileName(input), Hash(rom), context,
                Scope, StatePolicy, Copies.CopyPolicy, ExportByteLimit, sources.AsReadOnly(),
                copies.SourceEvidence, copies.Descriptors, copies.GeneratedProgram, copies.GeneratedDescriptors,
                collisionMasks, collisionPalette, levelOwners.Values.OrderBy(value => value.Metadata.Index).ToArray(),
                contexts.AsReadOnly(), artifacts.AsReadOnly());
            Add("gbc-map-copies-manifest.json", "manifest", GbcAudioEventsCommand.SerializeBounded(manifest,
                GbcMapCopiesJsonContext.Default.Manifest, ExportByteLimit - totalBytes), false);
            // Materialize and validate the complete batch before the first file is published.
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                protection.RejectAliases(file.Path);
            }
            foreach (var file in files)
                SourceSafeOutputFile.WriteTransactionally(file.Path, protection,
                    temporary => File.WriteAllBytes(temporary, file.Bytes), token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcMapCopies.Completed", contexts.Count, contexts.Count * 2, Markup.Escape(root)));
            return 0;

            SourceFile LevelSource(GbcThps3LevelCatalog.Source source, byte[] bytes) =>
                Source(source.Bank, source.Address, source.RomOffset, bytes, source.Sha256);

            SourceFile Source(int bank, int address, int offset, byte[] bytes, string sha256)
            {
                if (Hash(bytes) != sha256 || !rom.AsSpan(offset, bytes.Length).SequenceEqual(bytes))
                    throw new InvalidDataException("Map-copy source identity differs from its catalog");
                if (sourceByRange.TryGetValue((offset, bytes.Length), out var existing))
                {
                    if (existing.Bank != bank || existing.Address != address || existing.Sha256 != sha256)
                        throw new InvalidDataException("Conflicting map-copy source ownership");
                    return existing;
                }
                var path = $"sources/rom-{bank:x2}-{address:x4}-{bytes.Length}.bin";
                Add(path, "originalCartridgeRange", bytes);
                var value = new SourceFile(bank, address, offset, bytes.Length, sha256, path);
                sourceByRange.Add((offset, bytes.Length), value);
                sources.Add(value);
                return value;
            }

            void Add(string name, string kind, byte[] bytes, bool describe = true)
            {
                token.ThrowIfCancellationRequested();
                var path = ArchiveExtractionPath.GetContainedPath(root, name, "GBC map copies");
                if (!names.Add(name) || Directory.Exists(path)) throw new InvalidDataException("Duplicate or directory map-copy destination");
                for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                    if (File.Exists(parent)) throw new InvalidDataException("Map-copy destination ancestor is a file");
                protection.RejectAliases(path);
                if (files.Count >= 4096 || bytes.Length > ExportByteLimit - totalBytes)
                    throw new InvalidDataException("Map-copy export exceeds its file or byte bound");
                files.Add((path, bytes));
                totalBytes += bytes.Length;
                if (describe) artifacts.Add(new Artifact(name, kind, bytes.Length, Hash(bytes)));
            }

            RasterInfo Raster(string path, string kind, Image<Rgba32> image)
            {
                token.ThrowIfCancellationRequested();
                var pixels = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(pixels);
                var bytes = ImageWriter.WritePngToMemory(image.Width, image.Height, pixels);
                Add(path, kind, bytes);
                return new RasterInfo(path, kind, image.Width, image.Height, Hash(pixels), Hash(bytes));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
                                       UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static IEnumerable<string> AdjacentSources(string input, CancellationToken token)
    {
        var count = 0;
        long bytes = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(input)!))
        {
            token.ThrowIfCancellationRequested();
            bytes += new FileInfo(path).Length;
            if (++count > 4096 || bytes > 128 * 1024 * 1024)
                throw new InvalidDataException("Map-copy adjacent source inventory exceeds its bound");
            yield return path;
        }
    }

    private static byte[] Words(ushort[] words)
    {
        var bytes = new byte[words.Length * 2];
        for (var index = 0; index < words.Length; index++)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2, 2), words[index]);
        return bytes;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal sealed record SourceFile(int Bank, int Address, int RomOffset, int Bytes, string Sha256, string Path);
    internal sealed record Artifact(string Path, string Kind, int Bytes, string Sha256);
    internal sealed record RasterInfo(string Path, string Kind, int Width, int Height, string RgbaSha256, string PngSha256);
    internal sealed record Step(int Ordinal, int DescriptorAddress, string DescriptorHex, bool InstallsGeneratedDescriptor,
        int CellCount, string BeforeWramSha256, string AfterWramSha256, int InitialWramBank, int FinalWramBank,
        int StackPointerDelta, Copies.Registers ReturnedRegisters, IReadOnlyList<Copies.MapAction> Actions);
    internal sealed record StreamFile(int Slot, SourceFile Source);
    internal sealed record LevelOwner(GbcThps3LevelCatalog.Level Metadata, SourceFile Descriptor, SourceFile Name,
        SourceFile Palette, SourceFile VisualDictionary, SourceFile CollisionDictionary, SourceFile Setup,
        IReadOnlyList<StreamFile> Streams);
    internal sealed record Context(int Index, int LevelIndex, string LevelName, string Kind, int WidthMetatiles,
        int HeightMetatiles, string Directory, string InitialWramSha256, string ResultingWramSha256,
        IReadOnlyList<Step> Steps, IReadOnlyList<RasterInfo> Rasters);
    internal sealed record Manifest(int SchemaVersion, string TitleId, string InputName, string RomSha256,
        int? SelectedContext, string Scope, string StatePolicy, string CopyPolicy, int ExportByteLimit,
        IReadOnlyList<SourceFile> Sources, IReadOnlyList<Copies.Evidence> SourceEvidence,
        IReadOnlyList<Copies.Descriptor> Descriptors, Copies.GeneratedProgramSource GeneratedProgram,
        IReadOnlyList<Copies.GeneratedDescriptor> GeneratedDescriptors, SourceFile CollisionMasks,
        SourceFile CollisionDiagnosticPalette, IReadOnlyList<LevelOwner> LevelOwners,
        IReadOnlyList<Context> Contexts, IReadOnlyList<Artifact> Artifacts);
}
