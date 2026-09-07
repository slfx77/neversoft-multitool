using System.Collections.Concurrent;
using System.Diagnostics;
using static SampleGenerator.SampleGeneratorBuildOperations;
using static SampleGenerator.SampleGeneratorConfig;

namespace SampleGenerator;

static class Program
{
    static int Main(string[] args)
    {
        CliOptions options;
        try
        {
            options = ParseArguments(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"Argument error: {ex.Message}");
            Console.Error.WriteLine();
            PrintUsage();
            return 2;
        }

        if (options.SelfTest)
        {
            var result = SampleGeneratorSelfTests.Run();
            if (result != 0) return result;
            result = SampleGeneratorMobileSelfTests.Run();
            if (result != 0) return result;
            result = SampleGeneratorMobileCatalogSelfTests.Run();
            if (result != 0) return result;
            result = SampleGeneratorMobileImportSelfTests.Run();
            if (result != 0) return result;
            return SampleGeneratorGbcSelfTests.Run();
        }

        if (options.Help)
        {
            PrintUsage();
            return 0;
        }

        try
        {
            Configure(
                options.GbcArchives.Length != 0 ? Path.GetDirectoryName(Path.GetFullPath(options.GbcArchives[0])) : options.MobileRoot ?? options.MediaRoot,
                options.ResearchRoot,
                options.SampleRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or DirectoryNotFoundException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Configuration error: {ex.Message}");
            Console.Error.WriteLine();
            PrintUsage();
            return 2;
        }

        if (options.GbcArchives.Length != 0)
        {
            try { return SampleGeneratorGbcOperations.Run(options.GbcArchives, options.BuildFilter); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine($"GBC import error: {ex.Message}");
                return 1;
            }
        }

        if (options.MobileRoot != null)
        {
            try
            {
                return SampleGeneratorMobileOperations.Run(options.BuildFilter);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Mobile import error: {ex.Message}");
                return 1;
            }
        }

        var buildFilter = options.BuildFilter;
        var repopulate = options.Repopulate;

        var selectedBuilds = Builds
            .Where(build => string.IsNullOrWhiteSpace(buildFilter) ||
                build.Name.Contains(buildFilter, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (selectedBuilds.Length == 0)
        {
            Console.WriteLine(string.IsNullOrWhiteSpace(buildFilter)
                ? "No builds configured."
                : $"No builds matched --build \"{buildFilter}\".");
            return 1;
        }

        Console.WriteLine("Generating Sample/Builds (mirrored disc tree, archives unpacked in-place)...");
        Console.WriteLine($"Media root: {ResearchMedia}");
        Console.WriteLine($"Research cache: {ResearchBuilds}");
        Console.WriteLine($"Sample output: {SampleBuilds}");
        if (!string.IsNullOrWhiteSpace(buildFilter))
            Console.WriteLine($"Build filter: {buildFilter}");
        if (repopulate)
            Console.WriteLine("Repopulate: research trees re-extract from Media disc images");
        Console.WriteLine();

        var stopwatch = Stopwatch.StartNew();
        var results = new ConcurrentBag<BuildResult>();
        var consoleLock = new object();

        Parallel.ForEach(selectedBuilds, build =>
        {
            BuildResult result;
            try
            {
                result = RunBuild(build.Name, build.SearchSubdir, build.Mode, repopulate);
            }
            catch (Exception ex)
            {
                lock (consoleLock)
                    Console.Error.WriteLine($"  ERROR: {build.Name}: {ex.GetType().Name}: {ex.Message}");
                result = new BuildResult(build.Name, 0, 0, Missing: true);
            }

            results.Add(result);

            // Stream per-build status as soon as it completes, so a hung worker doesn't
            // hide the progress of the others.
            lock (consoleLock)
            {
                if (result.Missing)
                {
                    Console.WriteLine($"  MISSING: {result.Name}");
                }
                else
                {
                    var detail = result.ArchivesExtracted > 0
                        ? $" ({result.ArchivesExtracted} archives extracted)"
                        : string.Empty;
                    Console.WriteLine($"  {result.Name}: {result.FileCount} files{detail}");
                }
            }
        });

        var totalBuilds = results.Count(r => !r.Missing);

        stopwatch.Stop();
        Console.WriteLine();
        Console.WriteLine($"Done. {totalBuilds} builds in {stopwatch.Elapsed.TotalSeconds:F1}s");
        return results.Any(result => result.Missing) ? 1 : 0;
    }

    private static CliOptions ParseArguments(string[] args)
    {
        string? mediaRoot = null;
        string? mobileRoot = null;
        var gbcArchives = new List<string>();
        string? researchRoot = null;
        string? sampleRoot = null;
        string? buildFilter = null;
        var repopulate = false;
        var selfTest = false;
        var help = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < args.Length; i++)
        {
            var option = args[i];
            if (!seen.Add(option) && !option.Equals("--gbc-archive", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Option specified more than once: {option}");

            switch (option.ToLowerInvariant())
            {
                case "--media-root":
                    mediaRoot = ReadOptionValue(args, ref i, option);
                    break;
                case "--mobile-root":
                    mobileRoot = ReadOptionValue(args, ref i, option);
                    break;
                case "--gbc-archive":
                    if (gbcArchives.Count >= 32) throw new ArgumentException("At most 32 GBC archives may be imported at once.");
                    gbcArchives.Add(ReadOptionValue(args, ref i, option));
                    break;
                case "--research-root":
                    researchRoot = ReadOptionValue(args, ref i, option);
                    break;
                case "--sample-root":
                    sampleRoot = ReadOptionValue(args, ref i, option);
                    break;
                case "--build":
                    buildFilter = ReadOptionValue(args, ref i, option);
                    break;
                case "--repopulate":
                    repopulate = true;
                    break;
                case "--self-test":
                    selfTest = true;
                    break;
                case "--help":
                case "-h":
                    help = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown option: {option}");
            }
        }

        if (mediaRoot != null && mobileRoot != null)
            throw new ArgumentException("Use either --media-root or --mobile-root, not both.");
        if (gbcArchives.Count != 0 && (mediaRoot != null || mobileRoot != null || repopulate))
            throw new ArgumentException("Use --gbc-archive separately from media/mobile roots and --repopulate.");

        return new CliOptions(
            mediaRoot,
            mobileRoot,
            gbcArchives.ToArray(),
            researchRoot,
            sampleRoot,
            buildFilter,
            repopulate,
            selfTest,
            help);
    }

    private static string ReadOptionValue(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith('-'))
            throw new ArgumentException($"{option} requires a value.");

        return args[++index];
    }

    private sealed record CliOptions(
        string? MediaRoot,
        string? MobileRoot,
        string[] GbcArchives,
        string? ResearchRoot,
        string? SampleRoot,
        string? BuildFilter,
        bool Repopulate,
        bool SelfTest,
        bool Help);

    static void PrintUsage()
    {
        Console.WriteLine("Usage: SampleGenerator --media-root <path> [options]");
        Console.WriteLine("       SampleGenerator --mobile-root <path> [options]");
        Console.WriteLine("       SampleGenerator --gbc-archive <zip> [--gbc-archive <zip> ...] [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --media-root <path>     Configured media tree (or NEVERSOFT_MEDIA_ROOT).");
        Console.WriteLine("  --mobile-root <path>    Inventory/import a mixed mobile collection instead of configured media.");
        Console.WriteLine("  --gbc-archive <zip>    Import an explicit GBC cartridge archive; repeat for multiple sources.");
        Console.WriteLine("  --research-root <path> Extracted-build cache (or NEVERSOFT_RESEARCH_ROOT).");
        Console.WriteLine("  --sample-root <path>   Generated sample tree (or NEVERSOFT_SAMPLE_ROOT).");
        Console.WriteLine("  --build <text>         Process only matching configured builds or mobile titles.");
        Console.WriteLine("  --repopulate           Delete and re-extract matching research-cache builds.");
        Console.WriteLine("  --self-test            Run path, mobile classification, and ZIP integrity checks without media.");
        Console.WriteLine("  --help, -h             Show this help.");
    }
}
