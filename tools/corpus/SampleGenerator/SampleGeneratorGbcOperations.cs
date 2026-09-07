using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gbc;
using static SampleGenerator.SampleGeneratorConfig;

namespace SampleGenerator;

/// <summary>Explicit, source-preserving GBC archive import with cartridge-level deduplication.</summary>
internal static class SampleGeneratorGbcOperations
{
    internal sealed record Title(string Id, string Name, string ManufacturerCode, string HeaderTitle)
    {
        public string BuildName => $"{Name} (GBC - Variants)";
    }
    internal static readonly Title[] Titles =
    [
        new("thps-gbc", "Tony Hawk's Pro Skater", "BTFE", "TONYHAWK'SP"),
        new("thps2-gbc", "Tony Hawk's Pro Skater 2", "BTGE", "TONYHAWK'S2"),
        new("thps3-gbc", "Tony Hawk's Pro Skater 3", "B3TE", "TONYHAWKPS3")
    ];
    internal sealed record Package(string Sha256, int Bytes, string MemberName, uint MemberCrc32, string[] Sources);
    internal sealed record Variant(Title Title, string RomSha256, int RomBytes, string OutputPath,
        string RomPath, GbcCartridgeHeader Header, Package[] Packages);
    internal sealed record Catalog(int SchemaVersion, string? BuildFilter, int SourceFiles, int UniquePackages,
        int DuplicatePackages, int UniqueRoms, Variant[] Variants);
    private sealed record ReadPackage(byte[] Source, byte[] Rom, GbcCartridgeHeader Header, Title Title, string Member, uint Crc);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private const long MaximumRetainedPackageBytes = 256L * 1024 * 1024;

    internal static int Run(IReadOnlyList<string> inputs, string? buildFilter)
    {
        if (inputs.Count is < 1 or > 32) throw new ArgumentException("Supply 1..32 explicit GBC ZIP archives");
        var inputPaths = new List<string>();
        foreach (var input in inputs)
        {
            if (inputPaths.Count >= 32) throw new ArgumentException("GBC input enumeration exceeds 32 archives");
            inputPaths.Add(Path.GetFullPath(input));
        }
        if (inputPaths.Count == 0) throw new ArgumentException("No GBC archive inputs");
        var paths = inputPaths.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var held = new List<FileStream>();
        try
        {
            var unique = new Dictionary<string, ReadPackage>(StringComparer.Ordinal);
            var aliases = new Dictionary<string, List<string>>(StringComparer.Ordinal); long total = 0;
            foreach (var path in paths)
            {
                if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("GBC archive input must be a ZIP: " + path);
                foreach (var root in new[] { ResearchBuilds, SampleBuilds })
                    if (SampleGeneratorPathSafety.IsStrictDescendant(path, root))
                        throw new InvalidOperationException("GBC originals must be outside both output roots");
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); held.Add(stream);
                if (stream.Length is < 22 or > 16 * 1024 * 1024 || stream.Length > 128 * 1024 * 1024 - total)
                    throw new InvalidDataException("GBC source archive batch exceeds its bound");
                var remaining = MaximumRetainedPackageBytes - unique.Values.Sum(value => (long)value.Source.Length + value.Rom.Length);
                if (stream.Length > remaining) throw new InvalidDataException("Retained GBC package data exceeds 256 MiB");
                total += stream.Length; var bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes);
                var hash = Hash(bytes);
                if (aliases.TryGetValue(hash, out var sources)) { sources.Add(path); continue; }
                aliases.Add(hash, [path]); unique.Add(hash, ReadPackageBytes(bytes,
                    (int)Math.Min(GbcCartridgeHeader.MaximumRomBytes, remaining - stream.Length)));
            }
            foreach (var hash in unique.Where(pair => !MatchesFilter(pair.Value.Title, buildFilter)).Select(pair => pair.Key).ToArray())
            { unique.Remove(hash); aliases.Remove(hash); }
            if (unique.Count == 0) throw new InvalidDataException("No supplied GBC cartridges match the build filter");
            // Incremental imports retain every validated earlier cartridge, repack and source
            // alias. Reconstruct missing root copies from the other root's verified originals.
            foreach (var root in new[] { ResearchBuilds, SampleBuilds }) MergeExisting(root, unique, aliases);
            var variants = unique.GroupBy(pair => Hash(pair.Value.Rom)).Select(group =>
            {
                var first = group.First().Value; var relative = $"{first.Title.BuildName}/Variants/{group.Key}";
                return new Variant(first.Title, group.Key, first.Rom.Length, relative, relative + "/game.gbc", first.Header,
                    group.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new Package(pair.Key,
                        pair.Value.Source.Length, pair.Value.Member, pair.Value.Crc, aliases[pair.Key].ToArray())).ToArray());
            }).OrderBy(variant => variant.Title.Id, StringComparer.Ordinal)
                .ThenBy(variant => variant.RomSha256, StringComparer.Ordinal).ToArray();
            if (variants.Any(variant => variant.Packages.Length > 32))
                throw new InvalidDataException("Merged GBC variant exceeds 32 packages");
            var sourceCount = aliases.Values.Sum(sources => sources.Count);
            var catalog = new Catalog(1, buildFilter, sourceCount, unique.Count, sourceCount - unique.Count, variants.Length, variants);
            var catalogBytes = JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions);
            if (catalogBytes.Length > 4 * 1024 * 1024)
                throw new InvalidDataException("Merged GBC catalog exceeds 4 MiB");
            var protectedSources = TransactionalOutputFile.PrepareSources(paths);
            var planned = new List<(string Path, byte[] Bytes, bool Replace)>(); var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase); long plannedBytes = 0;
            foreach (var root in new[] { ResearchBuilds, SampleBuilds })
            {
                foreach (var variant in variants)
                {
                    Add(root, variant.RomPath, unique[variant.Packages[0].Sha256].Rom);
                    foreach (var package in variant.Packages)
                        Add(root, variant.OutputPath + "/Sources/" + package.Sha256 + "/original.zip", unique[package.Sha256].Source);
                    Add(root, variant.OutputPath + "/variant.json", JsonSerializer.SerializeToUtf8Bytes(variant, JsonOptions), true);
                }
                foreach (var title in variants.GroupBy(variant => variant.Title))
                    Add(root, title.Key.BuildName + "/gbc-index.json", JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, title = title.Key, variants = title.ToArray() }, JsonOptions), true);
                Add(root, "gbc-catalog.json", catalogBytes, true);
                var summary = new StringBuilder("# GBC cartridge corpus\n\n")
                    .AppendLine($"{sourceCount} source archive references; {unique.Count} unique packages; {variants.Length} distinct cartridges.")
                    .AppendLine("\nROM bytes and original packages are preserved. Asset decoding is tracked separately.\n")
                    .AppendLine("| Title | ROM bytes | Banks | SHA-256 | Source paths |")
                    .AppendLine("| --- | ---: | ---: | --- | ---: |");
                foreach (var variant in variants) summary.AppendLine($"| {variant.Title.Name} | {variant.RomBytes} | {variant.Header.RomBanks} | {variant.RomSha256} | {variant.Packages.Sum(package => package.Sources.Length)} |");
                Add(root, "gbc-catalog.md", Encoding.UTF8.GetBytes(summary.ToString()), true);
            }
            // Resolve and materialize the complete two-root plan before its first write.
            foreach (var output in planned)
            {
                if (Matches(output.Path, output.Bytes)) continue;
                protectedSources.RejectAliases(output.Path);
                if (!output.Replace && File.Exists(output.Path)) throw new InvalidDataException("Existing immutable GBC artifact differs: " + output.Path);
            }
            foreach (var output in planned)
            {
                if (Matches(output.Path, output.Bytes)) continue;
                if (!output.Replace && File.Exists(output.Path)) throw new InvalidDataException("Immutable GBC artifact changed after preflight: " + output.Path);
                TransactionalOutputFile.WriteTransactionally(output.Path, protectedSources, temporary => File.WriteAllBytes(temporary, output.Bytes));
            }
            foreach (var variant in variants) Console.WriteLine($"  {variant.Title.BuildName}: {variant.RomBytes:N0} bytes, {variant.Header.RomBanks} banks, {variant.Packages.Sum(package => package.Sources.Length)} source paths");
            Console.WriteLine($"GBC catalog: {sourceCount} source references, {unique.Count} packages, {variants.Length} cartridges; originals unchanged.");
            return 0;

            void Add(string root, string relative, byte[] bytes, bool replace = false)
            {
                var path = SampleGeneratorPathSafety.ResolveDestinationPath(root, relative);
                if (!destinations.Add(path)) throw new InvalidDataException("Duplicate GBC output destination");
                if (Directory.Exists(path)) throw new InvalidDataException("GBC file destination is a directory: " + path);
                var parent = Path.GetDirectoryName(path);
                while (parent != null && SampleGeneratorPathSafety.IsStrictDescendant(parent, root))
                {
                    if (File.Exists(parent)) throw new InvalidDataException("GBC output parent is an existing file: " + parent);
                    parent = Path.GetDirectoryName(parent);
                }
                plannedBytes += bytes.Length;
                if (plannedBytes > 256L * 1024 * 1024) throw new InvalidDataException("GBC complete output plan exceeds 256 MiB");
                planned.Add((path, bytes, replace));
            }
        }
        finally { foreach (var stream in held) stream.Dispose(); }
    }

    private static ReadPackage ReadPackageBytes(byte[] bytes, int maximumRomBytes = GbcCartridgeHeader.MaximumRomBytes)
    {
        using var memory = new MemoryStream(bytes, writable: false); using var archive = new ZipArchive(memory, ZipArchiveMode.Read);
        if (archive.Entries.Count is < 1 or > 256)
            throw new InvalidDataException("GBC archive member inventory exceeds its bound");
        long expanded = 0;
        foreach (var member in archive.Entries)
        {
            if (member.Length < 0 || member.Length > 16 * 1024 * 1024 - expanded)
                throw new InvalidDataException("GBC archive expansion exceeds 16 MiB");
            expanded += member.Length;
        }
        _ = SampleGeneratorMobileArchive.PayloadHash(archive); // complete path, declared-size and CRC validation
        var romEntries = archive.Entries.Where(entry => entry.FullName.EndsWith(".gbc", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (romEntries.Length != 1 || romEntries[0].Length > Math.Min(GbcCartridgeHeader.MaximumRomBytes, maximumRomBytes))
            throw new InvalidDataException("Expected exactly one bounded .gbc cartridge per ZIP");
        var entry = romEntries[0]; var rom = new byte[(int)entry.Length]; using (var stream = entry.Open()) stream.ReadExactly(rom);
        var header = GbcCartridgeHeader.Read(rom);
        var title = Titles.SingleOrDefault(title => title.ManufacturerCode == header.ManufacturerCode && title.HeaderTitle == header.Title);
        if (title == null || header.NewLicenseeCode != "52" || header.OldLicenseeCode != 0x33)
            throw new InvalidDataException("Unrecognized Tony Hawk GBC cartridge header");
        return new(bytes, rom, header, title, entry.FullName, entry.Crc32);
    }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool MatchesFilter(Title title, string? filter) => string.IsNullOrWhiteSpace(filter)
        || title.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || title.Id.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private static void MergeExisting(string root, Dictionary<string, ReadPackage> unique, Dictionary<string, List<string>> aliases)
    {
        var catalogPath = SampleGeneratorPathSafety.ResolveDestinationPath(root, "gbc-catalog.json");
        if (!File.Exists(catalogPath)) return;
        using var stream = new FileStream(catalogPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("Existing GBC catalog exceeds 4 MiB");
        var data = new byte[(int)stream.Length]; stream.ReadExactly(data);
        Catalog catalog;
        try { catalog = JsonSerializer.Deserialize<Catalog>(data, JsonOptions) ?? throw new InvalidDataException("Empty GBC catalog"); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid existing GBC catalog", ex); }
        if (catalog.SchemaVersion != 1 || catalog.Variants is null || catalog.Variants.Length > 128)
            throw new InvalidDataException("Unsupported existing GBC catalog");
        foreach (var variant in catalog.Variants)
        {
            if (variant is null) throw new InvalidDataException("Null existing GBC variant");
            var title = Titles.SingleOrDefault(title => title == variant.Title);
            if (title == null || !IsHash(variant.RomSha256) || variant.Packages is not { Length: > 0 and <= 32 })
                throw new InvalidDataException("Invalid existing GBC variant identity");
            var expectedPath = $"{title.BuildName}/Variants/{variant.RomSha256}";
            if (variant.OutputPath != expectedPath || variant.RomPath != expectedPath + "/game.gbc")
                throw new InvalidDataException("Noncanonical existing GBC variant path");
            foreach (var package in variant.Packages)
            {
                if (package is null || !IsHash(package.Sha256) || package.Sources is not { Length: > 0 and <= 1024 }
                    || package.Sources.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("Invalid existing GBC package provenance");
                if (!unique.TryGetValue(package.Sha256, out var parsed))
                {
                    if (unique.Count >= 128) throw new InvalidDataException("Merged GBC catalog exceeds 128 packages");
                    var relative = expectedPath + "/Sources/" + package.Sha256 + "/original.zip";
                    // A missing cached original may be restored from the other root.
                    // An existing corrupt original is rejected instead of silently replaced.
                    var sourcePath = new[] { root, ResearchBuilds, SampleBuilds }.Distinct(StringComparer.OrdinalIgnoreCase)
                        .Select(cacheRoot => SampleGeneratorPathSafety.ResolveDestinationPath(cacheRoot, relative))
                        .FirstOrDefault(File.Exists) ?? throw new InvalidDataException("Missing cached GBC original: " + relative);
                    using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (source.Length is < 22 or > 16 * 1024 * 1024) throw new InvalidDataException("Unbounded cached GBC original");
                    var remaining = MaximumRetainedPackageBytes - unique.Values.Sum(value => (long)value.Source.Length + value.Rom.Length);
                    if (source.Length > remaining) throw new InvalidDataException("Merged GBC package data exceeds 256 MiB");
                    var bytes = new byte[(int)source.Length]; source.ReadExactly(bytes);
                    if (Hash(bytes) != package.Sha256) throw new InvalidDataException("Cached GBC original hash mismatch");
                    parsed = ReadPackageBytes(bytes, (int)Math.Min(GbcCartridgeHeader.MaximumRomBytes, remaining - source.Length));
                    unique.Add(package.Sha256, parsed); aliases.Add(package.Sha256, []);
                }
                if (parsed.Title != title || parsed.Header != variant.Header || parsed.Rom.Length != variant.RomBytes
                    || Hash(parsed.Rom) != variant.RomSha256 || parsed.Source.Length != package.Bytes
                    || parsed.Member != package.MemberName || parsed.Crc != package.MemberCrc32)
                    throw new InvalidDataException("Existing GBC metadata differs from its original bytes");
                var sources = aliases[package.Sha256];
                foreach (var path in package.Sources)
                    if (!sources.Contains(path, StringComparer.OrdinalIgnoreCase))
                    {
                        if (sources.Count >= 1024) throw new InvalidDataException("Merged GBC package provenance exceeds 1024 source paths");
                        sources.Add(path);
                    }
                sources.Sort(StringComparer.OrdinalIgnoreCase);
            }
        }
    }
    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool Matches(string path, byte[] bytes)
    {
        if (!File.Exists(path)) return false;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length != bytes.Length) return false;
        var existing = new byte[bytes.Length]; input.ReadExactly(existing);
        return existing.AsSpan().SequenceEqual(bytes);
    }
}
