namespace NeversoftMultitool.CLI;

/// <summary>Locates the authored neutral animation used by THPS4's hierarchy-only V1 skeletons.</summary>
internal static class SkaDefaultPoseResolver
{
    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly EnumerationOptions LocalNames = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        IgnoreInaccessible = false
    };

    internal static string? FindInstalledWindowsPose(string skeletonPath)
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(skeletonPath))!);
        var root = directory.Name.Equals("skeletons", StringComparison.OrdinalIgnoreCase) ? directory.Parent : directory;
        var archetype = DeriveArchetypeName(skeletonPath);
        var poses = root?.EnumerateDirectories("anims", LocalNames)
            .SelectMany(anims => anims.EnumerateDirectories())
            .Where(item => item.Name.Equals(archetype, StringComparison.OrdinalIgnoreCase))
            .SelectMany(item => item.EnumerateFiles("defaultska.dat", LocalNames))
            .Take(2).ToArray();
        return poses is { Length: 1 } ? poses[0].FullName : null;
    }

    // THPS4 V1 skeletons (pre-2003) stored no bind pose in the .ske file; the engine
    // instead loaded a single-frame "default animation" per skeleton archetype
    // (e.g. pre/anims/anims/skater_basics/Default.ska.ps2 or the Windows
    // data/anims/skater_basics/defaultska.dat) and used
    // its frame-0 rotations+translations as the bind. THUG source deprecated this and
    // moved neutral poses into .ske V2 (see Gfx/Skeleton.cpp:1147-1152).
    //
    // Defaults are scattered across level-specific subfolders (pre/Alc/, pre/zoo/,
    // pre/cnv/, pre/hof/, pre/jnk/, pre/lon/, pre/sf2/, etc.) — the archetype
    // directory name matches the skeleton filename stem, with one exception: the
    // human 50-bone rig (skeletons/human.ske, Ped_F.ske, Ped_M.ske) maps to
    // archetype "skater_basics".
    //
    // Strategy: recursively search the paths' nearest shared directory. This
    // contains sibling model/animation trees without accidentally walking an
    // entire user profile or filesystem when a default is absent.
    internal static string? FindDefaultPoseFile(string skeletonPath, string anySkaFilePath)
    {
        var archetype = DeriveArchetypeName(skeletonPath);
        if (archetype == null)
        {
            return null;
        }

        var fullSkeletonPath = Path.GetFullPath(skeletonPath);
        var fullAnimationPath = Path.GetFullPath(anySkaFilePath);
        var commonDirectory = FindCommonDirectory(fullSkeletonPath, fullAnimationPath);
        var searchRoots = new List<string>();
        if (commonDirectory != null &&
            !commonDirectory.Equals(Path.GetPathRoot(commonDirectory), PathComparison))
        {
            searchRoots.Add(commonDirectory);
        }
        else
        {
            // Unrelated paths on the same volume share only its root. Keep that
            // degenerate case local to each input rather than recursively
            // enumerating the whole volume.
            AddContainingDirectory(fullSkeletonPath, searchRoots);
            AddContainingDirectory(fullAnimationPath, searchRoots);
        }

        foreach (var root in searchRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                var directCandidate = FindDefaultPoseAtKnownLocation(root, archetype);
                if (directCandidate != null)
                {
                    return directCandidate;
                }

                foreach (var candidate in EnumerateDefaultPoseCandidates(root))
                {
                    var parentName = Path.GetFileName(Path.GetDirectoryName(candidate) ?? "");
                    if (string.Equals(parentName, archetype, StringComparison.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                // Skip directories we can't read.
            }
        }

        return null;
    }

    private static string? FindDefaultPoseAtKnownLocation(string root, string archetype)
    {
        ReadOnlySpan<string> animationDirectories =
        [
            "anims", "anims/anims", "Bits/anims", "bits/anims",
            "data/anims", "DATA/ANIMS", "pre/anims", "pre/anims/anims",
            "pre/Bits/anims", "pre/bits/anims", "Pre/Bits/anims"
        ];
        ReadOnlySpan<string> fileNames = ["defaultska.dat", "Default.ska.ps2", "default.ska.ps2"];

        foreach (var animationDirectory in animationDirectories)
        {
            foreach (var fileName in fileNames)
            {
                var candidate = Path.Combine(root, animationDirectory, archetype, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateDefaultPoseCandidates(string root)
    {
        // Walk each build tree once, then apply an exact case-insensitive name
        // gate to the small set of SKA-looking candidates.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        foreach (var candidate in Directory.EnumerateFiles(root, "*ska*", options))
        {
            var name = Path.GetFileName(candidate);
            if (name.Equals("default.ska.ps2", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("defaultska.dat", StringComparison.OrdinalIgnoreCase))
            {
                yield return candidate;
            }
        }
    }

    private static string? DeriveArchetypeName(string skeletonPath)
    {
        var stem = Path.GetFileNameWithoutExtension(skeletonPath);
        if (string.IsNullOrEmpty(stem))
        {
            return null;
        }

        // The 50-bone human skeleton is shipped under several names (human, Ped_F, Ped_M, etc.)
        // all pointing to byte-identical .ske data. Its default anim lives under "skater_basics".
        if (stem.Equals("human", StringComparison.OrdinalIgnoreCase) ||
            stem.StartsWith("ped_", StringComparison.OrdinalIgnoreCase))
        {
            return "skater_basics";
        }

        return stem;
    }

    private static string? FindCommonDirectory(string firstPath, string secondPath)
    {
        var secondAncestors = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        for (var directory = Path.GetDirectoryName(secondPath);
             !string.IsNullOrEmpty(directory);
             directory = Path.GetDirectoryName(directory))
        {
            secondAncestors.Add(directory);
        }

        for (var directory = Path.GetDirectoryName(firstPath);
             !string.IsNullOrEmpty(directory);
             directory = Path.GetDirectoryName(directory))
        {
            if (secondAncestors.Contains(directory))
            {
                return directory;
            }
        }

        return null;
    }

    private static void AddContainingDirectory(string path, List<string> results)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory) &&
            !results.Contains(directory,
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            results.Add(directory);
        }
    }
}
