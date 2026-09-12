namespace SampleGenerator;

internal static class SampleGeneratorConfig
{
    internal const string LegacyExtractedDirName = "Extracted";
    internal const string InstalledDirName = "Installed";
    internal const string SystemDirName = "System";

    internal static string ResearchMedia { get; private set; } = string.Empty;

    internal static string ResearchBuilds { get; private set; } = string.Empty;

    internal static string SampleBuilds { get; private set; } = string.Empty;

    internal static void Configure(string? mediaRoot, string? researchRoot, string? sampleRoot)
    {
        mediaRoot = FirstNonEmpty(mediaRoot, Environment.GetEnvironmentVariable("NEVERSOFT_MEDIA_ROOT"));
        researchRoot = FirstNonEmpty(researchRoot, Environment.GetEnvironmentVariable("NEVERSOFT_RESEARCH_ROOT"));
        sampleRoot = FirstNonEmpty(sampleRoot, Environment.GetEnvironmentVariable("NEVERSOFT_SAMPLE_ROOT"));

        if (string.IsNullOrWhiteSpace(mediaRoot))
            throw new ArgumentException(
                "A media root is required. Pass --media-root or set NEVERSOFT_MEDIA_ROOT.");

        var resolvedMedia = NormalizeRoot(mediaRoot, "media");
        if (!Directory.Exists(resolvedMedia))
            throw new DirectoryNotFoundException($"Media root does not exist: {resolvedMedia}");

        var resolvedResearch = string.IsNullOrWhiteSpace(researchRoot)
            ? Path.Combine(Directory.GetParent(resolvedMedia)!.FullName, "Builds")
            : NormalizeRoot(researchRoot, "research");
        resolvedResearch = NormalizeRoot(resolvedResearch, "research");

        var resolvedSample = string.IsNullOrWhiteSpace(sampleRoot)
            ? Path.Combine(FindRepositoryRoot(), "Sample", "Builds")
            : NormalizeRoot(sampleRoot, "sample");
        resolvedSample = NormalizeRoot(resolvedSample, "sample");

        EnsureRootsDoNotOverlap("media", resolvedMedia, "research", resolvedResearch);
        EnsureRootsDoNotOverlap("media", resolvedMedia, "sample", resolvedSample);
        EnsureRootsDoNotOverlap("research", resolvedResearch, "sample", resolvedSample);

        ResearchMedia = resolvedMedia;
        ResearchBuilds = resolvedResearch;
        SampleBuilds = resolvedSample;

        SampleGeneratorPathSafety.RejectReparseTraversal(ResearchBuilds, ResearchBuilds);
        SampleGeneratorPathSafety.RejectReparseTraversal(SampleBuilds, SampleBuilds);
        Directory.CreateDirectory(ResearchBuilds);
        Directory.CreateDirectory(SampleBuilds);
        SampleGeneratorPathSafety.RejectReparseTraversal(ResearchBuilds, ResearchBuilds);
        SampleGeneratorPathSafety.RejectReparseTraversal(SampleBuilds, SampleBuilds);
    }

    private static string? FirstNonEmpty(string? preferred, string? fallback) =>
        !string.IsNullOrWhiteSpace(preferred) ? preferred : fallback;

    private static string NormalizeRoot(string path, string label)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Directory.GetParent(fullPath) == null)
            throw new ArgumentException($"The {label} root cannot be a filesystem root: {fullPath}");
        return fullPath;
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException(
            "Could not find the repository root; pass --sample-root or set NEVERSOFT_SAMPLE_ROOT.");
    }

    private static void EnsureRootsDoNotOverlap(
        string leftLabel,
        string left,
        string rightLabel,
        string right)
    {
        if (IsSameOrDescendant(left, right) || IsSameOrDescendant(right, left))
        {
            throw new ArgumentException(
                $"The {leftLabel} and {rightLabel} roots must not overlap: '{left}' and '{right}'.");
        }
    }

    private static bool IsSameOrDescendant(string candidate, string root)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return candidate.Equals(root, comparison) ||
               candidate.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }
}
