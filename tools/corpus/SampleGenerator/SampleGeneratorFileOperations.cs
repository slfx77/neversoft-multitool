using static SampleGenerator.SampleGeneratorConfig;

namespace SampleGenerator;

/// <summary>
///     The tree copy and guarded delete the mobile and GBC import routes share. Split out of the
///     console-build pipeline (SampleGeneratorBuildOperations, removed 2026-09-09 when that route
///     moved to the sibling CorpusTool repository) so the importers keep exactly the behaviour they
///     were validated against.
/// </summary>
internal static class SampleGeneratorFileOperations
{
    /// <summary>
    /// Recursive file copy from src → dest. Wipes dest first.
    /// </summary>
    internal static int MirrorTree(string srcDir, string destDir)
    {
        destDir = SampleGeneratorPathSafety.ResolveConfiguredOutputDirectory(destDir);
        DeleteTree(destDir);
        Directory.CreateDirectory(destDir);

        var count = 0;
        foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(srcDir, file);
            var targetPath = SampleGeneratorPathSafety.ResolveDestinationPath(destDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            File.Copy(file, targetPath, overwrite: true);
            // File.Copy preserves the read-only attribute (MSI payloads ship
            // them), which breaks the NEXT regeneration's wipe — normalize.
            File.SetAttributes(targetPath, FileAttributes.Normal);
            count++;
        }

        return count;
    }

    /// <summary>
    /// Deletes a per-build cache/output tree after proving that it is a strict
    /// descendant of one of the configured writable roots. Reparse points are
    /// rejected so normalization cannot escape through a junction or symlink.
    /// </summary>
    internal static void DeleteTree(string dir)
    {
        DeleteTreeUnder(dir, [ResearchBuilds, SampleBuilds]);
    }

    private static void DeleteTreeUnder(string dir, IReadOnlyCollection<string> allowedRoots)
    {
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        var allowedRoot = allowedRoots.FirstOrDefault(
            root => SampleGeneratorPathSafety.IsStrictDescendant(target, root));
        if (allowedRoot == null)
        {
            throw new InvalidOperationException(
                $"Refusing recursive deletion outside configured output roots: {target}");
        }

        SampleGeneratorPathSafety.RejectReparseTraversal(allowedRoot, target);
        if (!Directory.Exists(target))
            return;

        NormalizeTreeForDeletion(target);
        Directory.Delete(target, recursive: true);
    }

    private static void NormalizeTreeForDeletion(string target)
    {
        var pending = new Stack<string>();
        pending.Push(target);

        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            var directoryAttributes = File.GetAttributes(directory);
            if ((directoryAttributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Refusing to delete through a reparse point: {directory}");

            foreach (var entry in Directory.EnumerateFileSystemEntries(
                         directory,
                         "*",
                         SearchOption.TopDirectoryOnly))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException($"Refusing to delete a tree containing a reparse point: {entry}");
                    pending.Push(entry);
                }
                else
                {
                    File.SetAttributes(entry, FileAttributes.Normal);
                }
            }
        }
    }
}
