using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using static SampleGenerator.SampleGeneratorBuildOperations;
using static SampleGenerator.SampleGeneratorConfig;

namespace SampleGenerator;

internal static class SampleGeneratorMobileOperations
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal static int Run(string? buildFilter)
    {
        Console.WriteLine($"Inventorying mobile packages: {ResearchMedia}");
        Console.WriteLine($"Research cache: {ResearchBuilds}");
        Console.WriteLine($"Sample output: {SampleBuilds}");
        var variantsByHash = new Dictionary<string, MobileVariant>(StringComparer.Ordinal);
        foreach (var path in EnumerateSourceFiles(ResearchMedia).Order(StringComparer.Ordinal))
        {
            using var source = File.OpenRead(path);
            var sha = Convert.ToHexStringLower(SHA256.HashData(source));
            var relative = Path.GetRelativePath(ResearchMedia, path).Replace('\\', '/');
            if (variantsByHash.TryGetValue(sha, out var duplicate))
            {
                duplicate.Sources.Add(relative);
                continue;
            }

            var variant = new MobileVariant { Sha256 = sha, Size = source.Length };
            variant.Sources.Add(relative);
            variantsByHash.Add(sha, variant);
            var extension = Path.GetExtension(path);
            if (!extension.Equals(".jar", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                variant.Status = "unrecognized";
                variant.ClassificationReason = "Not a JAR or ZIP package; retained in catalog only.";
                continue;
            }

            try
            {
                source.Position = 0;
                using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
                variant.Manifest = SampleGeneratorMobileArchive.ReadManifest(archive);
                var classification = SampleGeneratorMobileCatalog.Classify(
                    variant.Manifest, archive.Entries.Select(entry => entry.FullName).ToArray());
                variant.Title = classification.Title;
                variant.ClassificationReason = classification.Reason;
                variant.Flags = classification.Flags;
                variant.EntryGroups = SampleGeneratorMobileCatalog.DescribeEntries(archive);
                variant.Status = classification.Title switch
                {
                    null => "unrecognized",
                    { InScope: false } => "out-of-scope",
                    { Deferred: true } => "deferred",
                    var title when !MatchesFilter(title, buildFilter) => "not-selected",
                    _ => "ready",
                };
                if (variant.Status == "ready")
                    variant.PayloadSha256 = SampleGeneratorMobileArchive.PayloadHash(archive);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
            {
                variant.Status = variant.Title is { InScope: true } title && MatchesFilter(title, buildFilter)
                    ? "quarantined" : "invalid";
                variant.Error = ex.Message;
                Console.WriteLine($"  DAMAGED: {relative}: {ex.Message}");
            }
        }

        var variants = variantsByHash.Values
            .OrderBy(variant => variant.Title?.Id ?? "~", StringComparer.Ordinal)
            .ThenBy(variant => variant.Sha256, StringComparer.Ordinal).ToArray();
        var selected = variants.Where(variant => variant.Status is "ready" or "quarantined").ToArray();
        foreach (var build in selected.GroupBy(variant => variant.Title!))
        {
            var researchDir = SampleGeneratorPathSafety.ResolveDestinationPath(ResearchBuilds, build.Key.BuildName);
            var sampleDir = SampleGeneratorPathSafety.ResolveDestinationPath(SampleBuilds, build.Key.BuildName);
            // Mobile collections are small and their provenance may change between runs.
            // Regenerate only the selected title's cache, after the entire inventory has been read.
            DeleteTree(researchDir);
            Directory.CreateDirectory(researchDir);
            foreach (var variant in build)
            {
                var sourcePath = SampleGeneratorPathSafety.ResolveDestinationPath(ResearchMedia, variant.Sources[0]);
                var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
                var category = variant.Status == "quarantined" ? "Quarantine" : "Variants";
                var relativeDir = $"{category}/{variant.Sha256}";
                var variantDir = SampleGeneratorPathSafety.ResolveDestinationPath(researchDir, relativeDir);
                Directory.CreateDirectory(variantDir);
                var original = SampleGeneratorPathSafety.ResolveDestinationPath(variantDir, "original" + extension);
                File.Copy(sourcePath, original);
                File.SetAttributes(original, FileAttributes.Normal);
                using (var copied = File.OpenRead(original))
                {
                    if (Convert.ToHexStringLower(SHA256.HashData(copied)) != variant.Sha256)
                        throw new IOException($"Source changed during import: {variant.Sources[0]}");
                }
                variant.OutputPath = $"{build.Key.BuildName}/{relativeDir}";
                if (variant.Status == "ready")
                {
                    var contentsDir = SampleGeneratorPathSafety.ResolveDestinationPath(variantDir, "Contents");
                    SampleGeneratorMobileArchive.Extract(original, contentsDir);
                    variant.Status = "imported";
                }
                WriteJson(variantDir, "variant.json", variant);
            }
            WriteJson(researchDir, "mobile-index.json", new
            {
                schemaVersion = 1,
                title = build.Key,
                variants = build.ToArray(),
                // Related payloads remain distinct packages: MIDlet attributes can change behavior.
                relatedPayloads = build.Where(variant => variant.PayloadSha256 != null)
                    .GroupBy(variant => variant.PayloadSha256)
                    .Where(group => group.Count() > 1)
                    .Select(group => new { payloadSha256 = group.Key, packages = group.Select(v => v.Sha256).ToArray() })
                    .ToArray(),
            });
            var count = MirrorTree(researchDir, sampleDir);
            Console.WriteLine($"  {build.Key.BuildName}: {build.Count()} packages, {count} files");
        }

        var sourceCount = variants.Sum(variant => variant.Sources.Count);
        var missing = SampleGeneratorMobileCatalog.Titles.Where(title => title.InScope && !title.Deferred &&
            !variants.Any(variant => variant.Title?.Id == title.Id)).ToArray();
        var catalog = new MobileCatalog(1, ResearchMedia, buildFilter, sourceCount, variants.Length,
            sourceCount - variants.Length, missing, variants);
        WriteJson(ResearchBuilds, "mobile-catalog.json", catalog);
        WriteJson(SampleBuilds, "mobile-catalog.json", catalog);
        WriteSummary(ResearchBuilds, catalog);
        WriteSummary(SampleBuilds, catalog);
        Console.WriteLine($"Catalog: {sourceCount} source files, {variants.Length} unique packages, " +
                          $"{catalog.DuplicateCopies} exact duplicate copies.");
        Console.WriteLine($"Imported {selected.Count(variant => variant.Status == "imported")} packages; " +
                          $"preserved {selected.Count(variant => variant.Status == "quarantined")} damaged packages in Quarantine.");
        foreach (var title in missing.Where(title => MatchesFilter(title, buildFilter)))
            Console.WriteLine($"  NOT SUPPLIED: {title.BuildName}");
        if (selected.Length == 0 && !string.IsNullOrWhiteSpace(buildFilter))
        {
            Console.Error.WriteLine($"No in-scope mobile packages matched --build \"{buildFilter}\".");
            return 1;
        }
        return 0;
    }

    private static bool MatchesFilter(MobileTitle title, string? filter) =>
        string.IsNullOrWhiteSpace(filter) || title.BuildName.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private static void WriteJson<T>(string root, string relativePath, T value)
    {
        var path = SampleGeneratorPathSafety.ResolveDestinationPath(root, relativePath);
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions) + Environment.NewLine);
    }

    private static void WriteSummary(string root, MobileCatalog catalog)
    {
        List<string> lines =
        [
            "# Mobile collection inventory", "",
            $"{catalog.SourceFiles} source files; {catalog.UniquePackages} unique packages; {catalog.DuplicateCopies} exact duplicate copies.", "",
            "Scope: titles through Proving Ground; VERT and unofficial MeBoy wrappers excluded; Disney deferred.", "",
            $"Filter: {catalog.BuildFilter ?? "all titles"}. Full provenance, manifests, and hashes: [mobile-catalog.json](mobile-catalog.json).", "",
            "| Title | Platform | Sources | Unique | Imported | Quarantined | Disposition |",
            "| --- | --- | ---: | ---: | ---: | ---: | --- |",
        ];
        foreach (var title in SampleGeneratorMobileCatalog.Titles)
        {
            var variants = catalog.Variants.Where(variant => variant.Title?.Id == title.Id).ToArray();
            var disposition = !title.InScope ? "Out of scope" : title.Deferred ? "Deferred" :
                variants.Length == 0 ? "Not supplied" : !MatchesFilter(title, catalog.BuildFilter) ? "Not selected" : "Included";
            lines.Add($"| {title.Title} | {title.Platform} | {variants.Sum(variant => variant.Sources.Count)} | " +
                      $"{variants.Length} | {variants.Count(variant => variant.Status == "imported")} | " +
                      $"{variants.Count(variant => variant.Status == "quarantined")} | {disposition} |");
        }
        lines.AddRange(["", "## Packages needing review", ""]);
        foreach (var variant in catalog.Variants.Where(variant => variant.Error != null || variant.Title == null))
        {
            var source = System.Net.WebUtility.HtmlEncode(variant.Sources[0]);
            var reason = System.Net.WebUtility.HtmlEncode(variant.Error ?? variant.ClassificationReason);
            lines.Add($"- <code>{source}</code>: {reason}");
        }
        lines.AddRange(["", "Underground Level Pack is separate from Underground 2. Missing means absent from this collection, not proven lost media.", ""]);
        var path = SampleGeneratorPathSafety.ResolveDestinationPath(root, "mobile-catalog.md");
        File.WriteAllLines(path, lines);
    }

    private static IEnumerable<string> EnumerateSourceFiles(string directory)
    {
        SampleGeneratorPathSafety.RejectReparseTraversal(ResearchMedia, directory);
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Refusing source reparse point: {path}");
            if ((attributes & FileAttributes.Directory) == 0)
                yield return path;
            else
                foreach (var nested in EnumerateSourceFiles(path))
                    yield return nested;
        }
    }
}
