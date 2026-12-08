using System.Buffers.Binary;
using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports the owned THPS1/THPS2 terrain tables and their original sources.</summary>
public static partial class GbcTerrainCommand
{
    internal const int ExportByteLimit = 32 * 1024 * 1024;
    internal const string ValuePolicy =
        "Values are original little-endian unsigned words and explicitly identified selector bytes. Class meanings, collision response and alignment with rendered artwork are not inferred. THPS1 tables classify tile indices and attribute bit 3; THPS2 grids, bounded height prefixes and counted coordinate records are separate formats.";

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcTerrainCommand.Create.input.Help") };
        var level = new Option<int?>("--level") { Description = CliHelp.Get("CLI.Help.GbcTerrainCommand.Create.level.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.GbcTerrainCommand.Create.output.Help") };
        var command = new Command("gbc-terrain", CliHelp.Get("CLI.Help.GbcTerrainCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(level);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(level),
            result.GetValue(output), token));
        });
        return command;
    }

    internal static int Execute(string input, int? level = null, string? outputDirectory = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (level is < 0 or > 6) throw new ArgumentOutOfRangeException(nameof(level));
            input = Path.GetFullPath(input);
            using var handle = GbcCartridgeInput.Open(input, token,
                static length => length is 1048576 or 2097152);
            if (handle.Length is not (1048576 or 2097152))
                throw new InvalidDataException("Unsupported terrain cartridge extent");
            var rom = new byte[(int)handle.Length];
            handle.ReadExactly(rom);
            var hash = Hash(rom);
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-terrain"));
            var sources = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            var plan = new ExportPlan(root, sources, rom, token);
            string title;
            IReadOnlyList<Level> levels;
            SegmentExport? segments = null;
            if (hash == GbcThps1TerrainCatalog.SupportedSha256)
            {
                if (level is > 4) throw new ArgumentOutOfRangeException(nameof(level), "THPS1 levels are 0..4");
                title = "thps1-gbc";
                levels = BuildThps1(GbcThps1TerrainCatalog.Load(rom, token), plan, level, token);
            }
            else if (hash == GbcThps2TerrainGrid.SupportedSha256)
            {
                title = "thps2-gbc";
                var result = BuildThps2Grids(GbcThps2TerrainGrid.Load(rom, token), plan, level, token).ToList();
                result.AddRange(BuildThps2Profiles(rom, plan, level, token));
                levels = result.OrderBy(value => value.GlobalLevel).ToArray();
                if (level is null or 0 or 2 or 4 or 6)
                    segments = BuildThps2Segments(GbcThps2SegmentCatalog.Load(rom, token), plan, level, token);
            }
            else
            {
                throw new InvalidDataException("Terrain export requires an exact supported THPS1 or THPS2 cartridge");
            }

            var manifest = new Manifest(1, title, Path.GetFileName(input), hash, level, ValuePolicy,
                "A selected level retains every source needed to identify its exported terrain family. Sources may overlap; each file is an exact original range. No current gameplay state is assumed.",
                levels, plan.Sources.ToArray(), ExportByteLimit, segments);
            plan.Add("gbc-terrain-manifest.json", GbcAudioEventsCommand.SerializeBounded(manifest,
                GbcTerrainJsonContext.Default.Manifest, ExportByteLimit - plan.TotalBytes));
            plan.Publish();
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcTerrain.Completed", levels.Count, plan.Sources.Count, Markup.Escape(root)));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
                                       UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static IReadOnlyList<Level> BuildThps1(GbcThps1TerrainCatalog catalog, ExportPlan plan, int? selected,
        CancellationToken token)
    {
        var result = new List<Level>();
        foreach (var table in catalog.Tables.Where(value => selected is null || value.LevelIndex == selected))
        {
            token.ThrowIfCancellationRequested();
            var map = catalog.Maps[table.LevelIndex];
            var bindings = new List<Binding>
            {
                Bind("classRootTable", catalog.RootTable), Bind("classPointer", table.Pointer),
                Bind("ringConsumer", catalog.RingConsumer), Bind("worldConsumer", catalog.WorldConsumer),
                Bind("mapDescriptor", map.Descriptor), Bind("mapGrid", map.Grid),
                Bind("chunkPointerTable", map.ChunkPointerTable), Bind("metatileDictionary", map.MetatileDictionary)
            };
            foreach (var evidence in map.SelectorEvidence.Where(value => value.Role is
                         "levelProgressionStopsAt4" or "mapSelector213C" or "selectedMapIndex" or "chunkTableSelector"))
            {
                bindings.Add(Bind(evidence.Role, evidence.Source));
            }
            foreach (var chunk in map.Chunks)
            {
                bindings.Add(Bind($"chunk{chunk.Index}Pointer", chunk.Pointer));
                bindings.Add(Bind($"chunk{chunk.Index}Data", chunk.Data));
            }
            var words = plan.Words(0, Source(table.Source), 256, 2,
                "index = tile + ((attribute & 8) != 0 ? 256 : 0). The second row selects VRAM bank 1. C32C high-byte suppression is runtime state and is not applied to these raw words.");
            result.Add(new Level(table.LevelIndex, "tileClassification", map.Name,
                GbcThps1TerrainCatalog.Policy, null, map.WidthChunks, map.HeightChunks, bindings.AsReadOnly(), [words]));
        }
        return result.AsReadOnly();

        SourceRecord Source(GbcThps1LevelCatalog.Source source) =>
            plan.Source(source.Bank, source.Address, source.Bytes, source.Sha256);
        Binding Bind(string role, GbcThps1LevelCatalog.Source source) => new(role, Source(source));
    }

    private static IReadOnlyList<Level> BuildThps2Grids(GbcThps2TerrainGrid catalog, ExportPlan plan, int? selected,
        CancellationToken token)
    {
        var result = new List<Level>();
        foreach (var level in catalog.Levels.Where(value => selected is null || value.GlobalLevel == selected))
        {
            token.ThrowIfCancellationRequested();
            var bindings = new List<Binding>
            {
                Bind("globalSelection", level.Selection), Bind("root", level.Root),
                Bind("columnPointerTable", level.ColumnTable), Bind("initializer", catalog.Initializer),
                Bind("consumer", catalog.Consumer), Bind("mapper", catalog.Mapper),
                Bind("groupGate", catalog.GroupGate), Bind("controllerSamples", catalog.ControllerSamples)
            };
            var tables = new List<WordTable>();
            foreach (var column in level.Columns)
            {
                bindings.Add(Bind($"column{column.Index}Pointer", column.Pointer));
                tables.Add(plan.Words(column.Index, Source(column.Data), 32, 32,
                    "Original byte order: row = 31 - ((vertical & 255) >> 3); column = (horizontal & 255) >> 3. Table index is horizontal >> 8. Each cell covers 8x8 input units; vertical high byte is ignored."));
            }
            result.Add(new Level(level.GlobalLevel, "terrainGrid", null, GbcThps2TerrainGrid.CoordinatePolicy,
                level.Selector, null, null, bindings.AsReadOnly(), tables.AsReadOnly()));
        }
        return result.AsReadOnly();

        SourceRecord Source(GbcThps2TerrainGrid.Source source) =>
            plan.Source(source.Bank, source.Address, source.Bytes, source.Sha256);
        Binding Bind(string role, GbcThps2TerrainGrid.Source source) => new(role, Source(source));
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
                throw new InvalidDataException("Terrain adjacent source inventory exceeds its bound");
            yield return path;
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class ExportPlan(string root, SourceSafeOutputFile.PreparedSources sources, byte[] rom,
        CancellationToken token)
    {
        private readonly Dictionary<(int Bank, int Address, int Bytes), SourceRecord> _sources = [];
        private readonly List<(string Path, byte[] Bytes)> _files = [];
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyCollection<SourceRecord> Sources => _sources.Values;
        public int TotalBytes { get; private set; }

        public void Add(string name, byte[] bytes)
        {
            token.ThrowIfCancellationRequested();
            var path = ArchiveExtractionPath.GetContainedPath(root, name, "GBC terrain");
            if (!_names.Add(name) || Directory.Exists(path))
                throw new InvalidDataException("Duplicate or directory terrain output destination");
            for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                if (File.Exists(parent)) throw new InvalidDataException("Terrain output ancestor is a file");
            sources.RejectAliases(path);
            if (_files.Count >= 4096 || bytes.Length > ExportByteLimit - TotalBytes)
                throw new InvalidDataException("Terrain export exceeds its file or byte bound");
            TotalBytes += bytes.Length;
            _files.Add((path, bytes));
        }

        public SourceRecord Source(int bank, int address, int count, string expectedHash)
        {
            var key = (bank, address, count);
            if (_sources.TryGetValue(key, out var existing))
            {
                if (existing.Sha256 != expectedHash) throw new InvalidDataException("Inconsistent terrain source identity");
                return existing;
            }
            var offset = bank == 0 ? address : bank * 16384 + address - 0x4000;
            var bytes = rom.AsSpan(offset, count).ToArray();
            var hash = Hash(bytes);
            if (hash != expectedHash) throw new InvalidDataException("Terrain source identity differs from catalog");
            var name = $"sources/rom-{bank:x2}-{address:x4}-{count}.bin";
            Add(name, bytes);
            var source = new SourceRecord(bank, address, offset, count, hash, name);
            _sources.Add(key, source);
            return source;
        }

        public WordTable Words(int index, SourceRecord source, int width, int height, string order)
        {
            if (checked(width * height * 2) != source.Bytes)
                throw new InvalidDataException("Terrain word dimensions differ from their source extent");
            var words = new ushort[width * height];
            for (var word = 0; word < words.Length; word++)
                words[word] = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(source.RomOffset + word * 2, 2));
            return new WordTable(index, source, width, height, order, Array.AsReadOnly(words));
        }

        public void Publish()
        {
            foreach (var file in _files)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(file.Path);
            }
            foreach (var file in _files)
                SourceSafeOutputFile.WriteTransactionally(file.Path, sources,
                    temporary => File.WriteAllBytes(temporary, file.Bytes), token);
        }
    }

    internal sealed record SourceRecord(int Bank, int Address, int RomOffset, int Bytes, string Sha256, string Path);
    internal sealed record Binding(string Role, SourceRecord Source);
    internal sealed record WordTable(int Index, SourceRecord Source, int Width, int Height, string Order,
        IReadOnlyList<ushort> Values);
    internal sealed record Level(int GlobalLevel, string Family, string? Name, string CoordinatePolicy, int? Selector,
        int? MapWidthChunks, int? MapHeightChunks, IReadOnlyList<Binding> Bindings, IReadOnlyList<WordTable> WordTables);
    internal sealed record Manifest(int SchemaVersion, string TitleId, string InputName, string RomSha256,
        int? SelectedLevel, string ValuePolicy, string SourcePolicy, IReadOnlyList<Level> Levels,
        IReadOnlyList<SourceRecord> Sources, int ExportByteLimit,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SegmentExport? Thps2Segments);
}
