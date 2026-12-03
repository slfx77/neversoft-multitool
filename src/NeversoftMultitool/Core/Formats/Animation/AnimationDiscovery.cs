using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Locates SKA animation files associated with a given character (skinned
///     mesh). Used by the Character Preview tab to populate its animation list
///     after the user selects a character.
/// </summary>
internal static class AnimationDiscovery
{
    private static readonly string[] SkaSuffixes =
    [
        ".ska.ps2", ".ska.xbx", ".ska.wpc", ".ska.ngc", ".ska.psp", ".ska.xen", ".ska.ps3", ".ska"
    ];

    /// <summary>
    ///     Anim subdirs walked during ancestor search. Mirrors the conventions
    ///     used by <c>SkaCommand.FindCompressTable</c>:
    ///     <list type="bullet">
    ///         <item><c>Bits/anims/</c> — THPS4 PS2 (<c>pre/Bits/anims/</c>), THUG PS2 (<c>Pre/Bits/anims/</c>)</item>
    ///         <item><c>anims/</c> — THUG2/THAW/P8/PG PS2 (<c>DATAP/anims/</c>), THAW GC</item>
    ///         <item><c>bits/anims/</c> — THUG2 nested (<c>DATAP/pre/bits/anims/</c>)</item>
    ///         <item><c>pre/anims/</c> — THPS4-era characters that store anims under their own subtree</item>
    ///     </list>
    /// </summary>
    private static readonly string[] AnimSubdirNames =
        ["anims", "Anims", "Bits/anims", "bits/anims", "pre/anims", "Pre/anims"];

    /// <summary>
    ///     Walk the character's parent directories looking for known animation
    ///     subdirs and probe every <c>.ska*</c> file under them. PS1 character
    ///     <c>.psx</c> files are special-cased: their animations may be embedded
    ///     in the same file or ship in sibling animation-bank <c>.psx</c> files.
    /// </summary>
    public static IReadOnlyList<AnimationProbe> FindForCharacter(
        AssetSource skinSource, int? skeletonBoneCount, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (IsN64Character(skinSource))
        {
            ct.ThrowIfCancellationRequested();
            return N64EmbeddedAnimationDiscovery.CreateProbes(skinSource);
        }

        if (IsGbaCharacter(skinSource))
        {
            ct.ThrowIfCancellationRequested();
            return GbaEmbeddedAnimationDiscovery.CreateProbes(skinSource);
        }

        if (skinSource is ArchiveAssetSource zodiac &&
            ZodiacRiderNativeSource.Find(zodiac.Backend) is { } rider && rider.Entry == zodiac.Entry)
        {
            return ZodiacRiderClipDiscovery.CreateProbes(zodiac, ct);
        }

        if (IsNdsCharacter(skinSource))
        {
            ct.ThrowIfCancellationRequested();
            return NdsEmbeddedAnimationDiscovery.CreateProbes(skinSource);
        }

        if (IsPsxCharacter(skinSource))
        {
            return FindForPsxCharacter(skinSource, ct);
        }

        // A CUT can hold many unrelated equal-sized rigs. PSP ownership is
        // authored by CIF2 and numeric camera segments, never by track count.
        if (skinSource.EntryName.EndsWith(".skin.psp", StringComparison.OrdinalIgnoreCase))
        {
            return skinSource is ArchiveAssetSource pspSource
                ? PspCutAnimationCatalog.FindForCharacter(pspSource, skeletonBoneCount, ct)
                : [];
        }

        var fsPath = skinSource.FileSystemPath;
        if (fsPath == null)
        {
            // Archive-backed characters: scan the same archive (THPS3 packs a
            // character's Models/<char>/ and Anims/<char>/ in one PRE).
            return skinSource is ArchiveAssetSource archiveSource
                ? FindForArchiveCharacter(archiveSource, skeletonBoneCount, ct)
                : [];
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<AnimationProbe>();

        var dir = Path.GetDirectoryName(Path.GetFullPath(fsPath));
        while (!string.IsNullOrEmpty(dir))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var subdir in AnimSubdirNames)
            {
                var animRoot = Path.Combine(dir, subdir);
                if (!Directory.Exists(animRoot))
                {
                    continue;
                }

                AddFromDirectory(animRoot, skeletonBoneCount, seen, results, ct);
            }

            dir = Path.GetDirectoryName(dir);
        }

        return results;
    }

    /// <summary>
    ///     Probe every <c>.ska*</c> file recursively under <paramref name="root" />.
    ///     Used by the manual "Add folder…" picker.
    /// </summary>
    public static IReadOnlyList<AnimationProbe> FindInDirectory(
        string root,
        int? skeletonBoneCount,
        CancellationToken ct,
        bool includePsxAnimationBanks = false,
        AssetSource? targetCharacterSource = null)
    {
        ct.ThrowIfCancellationRequested();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<AnimationProbe>();
        if (includePsxAnimationBanks)
        {
            AddPsxBanksFromDirectory(root, skeletonBoneCount, targetCharacterSource, seen, results, ct);
        }
        else
        {
            AddFromDirectory(root, skeletonBoneCount, seen, results, ct);
        }

        return results;
    }

    /// <summary>
    ///     Probe every <c>.ska*</c> entry inside an archive backend. Used by the
    ///     manual "Add archive…" picker.
    /// </summary>
    public static IReadOnlyList<AnimationProbe> FindInArchive(
        ArchiveAssetBackend backend,
        int? skeletonBoneCount,
        CancellationToken ct,
        bool includePsxAnimationBanks = false,
        AssetSource? targetCharacterSource = null)
    {
        ct.ThrowIfCancellationRequested();

        var results = new List<AnimationProbe>();
        foreach (var entry in backend.Entries)
        {
            ct.ThrowIfCancellationRequested();

            var source = new ArchiveAssetSource(backend, entry);
            if (includePsxAnimationBanks)
            {
                if (!IsPsxAnimationBankFileName(entry.Name))
                {
                    continue;
                }

                var remap = CreatePsxBoneRemap(source, targetCharacterSource, skeletonBoneCount);
                results.AddRange(PsxAnimationBank.CreateProbes(
                    source, skeletonBoneCount, boneRemap: remap));
            }
            else
            {
                if (!IsAnimFileName(entry.Name))
                {
                    continue;
                }

                var probe = TryProbe(source, source.DisplayName, skeletonBoneCount);
                if (probe != null)
                {
                    results.Add(probe);
                }
            }
        }

        return results;
    }

    /// <summary>Reports whether a path looks like a SKA animation file.</summary>
    public static bool IsAnimFileName(string path)
    {
        return GetSkaSuffix(path) != null
               || Thps4PcDatAnimationFile.IsCandidateFileName(path);
    }

    /// <summary>
    ///     Returns the complete SKA/platform suffix used by both discovery and
    ///     output-stem normalization. Keeping one list prevents a format from
    ///     being selectable in directory mode but retaining a stray platform
    ///     extension in its output name (or vice versa).
    /// </summary>
    internal static string? GetSkaSuffix(string path)
    {
        return SkaSuffixes.FirstOrDefault(suffix =>
            path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsPsxAnimationBankFileName(string path)
    {
        return path.EndsWith(".psx", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsN64Character(AssetSource source)
    {
        return source.EntryName.EndsWith(".psx.n64", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGbaCharacter(AssetSource source)
    {
        return source.EntryName.EndsWith(
            MeshTypeDetector.GbaModelSuffix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNdsCharacter(AssetSource source)
    {
        return source.EntryName.EndsWith(
            MeshTypeDetector.NdsGeometrySuffix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPsxCharacter(AssetSource source)
    {
        return source.EntryName.EndsWith(".psx", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Same-archive discovery: prefer entries under an anims directory scoped
    ///     to the character's stem, then any anims directory, then every .ska*.
    /// </summary>
    private static IReadOnlyList<AnimationProbe> FindForArchiveCharacter(
        ArchiveAssetSource archiveSource, int? skeletonBoneCount, CancellationToken ct)
    {
        var backend = archiveSource.Backend;
        var charStem = Path.GetFileNameWithoutExtension(archiveSource.EntryName);

        var animDirEntries = backend.Entries
            .Where(e => IsAnimFileName(e.Name) &&
                        HasDirectorySegment(e.Directory, "anims"))
            .ToList();
        var charScoped = animDirEntries
            .Where(e => HasDirectorySegment(e.Directory, charStem))
            .ToList();
        var candidates = charScoped.Count > 0 ? charScoped : animDirEntries;

        var results = new List<AnimationProbe>();
        foreach (var entry in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var source = new ArchiveAssetSource(backend, entry);
            var probe = TryProbe(source, source.DisplayName, skeletonBoneCount);
            if (probe != null)
            {
                results.Add(probe);
            }
        }

        // No anims directory in this archive at all — probe every .ska* entry
        // (the bone-count flag still separates mismatches).
        return results.Count > 0 ? results : FindInArchive(backend, skeletonBoneCount, ct);
    }

    private static bool HasDirectorySegment(string directory, string segment)
    {
        return directory
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(candidate => candidate.Equals(segment, StringComparison.OrdinalIgnoreCase));
    }

    private static List<AnimationProbe> FindForPsxCharacter(AssetSource skinSource, CancellationToken ct)
    {
        byte[] data;
        try
        {
            data = skinSource.ReadBytes();
        }
        catch
        {
            return [];
        }

        PsxMeshFile? psxFile;
        try
        {
            psxFile = PsxMeshFile.Parse(data);
        }
        catch
        {
            return [];
        }

        // HIER is not a universal character marker. Apocalypse and THPS1
        // prototype characters are flat supers with valid 0x2A/0x2C animation
        // chunks, while some large level files carry animation data for placed
        // objects. The parser's super classification distinguishes the two.
        if (psxFile is not { IsSuperModel: true })
        {
            return [];
        }

        var boneCount = psxFile.Objects.Count;
        var results = new List<AnimationProbe>();
        results.AddRange(PsxAnimationBank.CreateProbes(
            skinSource, boneCount, static (_, label) => label));

        // Most PS1 characters don't embed their own anim table — animations ship
        // in sibling bank .psx files (anims_*.psx, companion libraries). This was
        // previously reachable only through the manual Add-folder picker.
        AddSiblingPsxBanks(skinSource, boneCount, results, ct);
        return results;
    }

    private static void AddSiblingPsxBanks(
        AssetSource skinSource, int boneCount, List<AnimationProbe> results, CancellationToken ct)
    {
        var charStem = Path.GetFileNameWithoutExtension(skinSource.EntryName);

        if (skinSource.FileSystemPath is { } fsPath)
        {
            var fullPath = Path.GetFullPath(fsPath);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { fullPath };
            var dir = Path.GetDirectoryName(fullPath);
            for (var depth = 0; depth < 2 && !string.IsNullOrEmpty(dir); depth++, dir = Path.GetDirectoryName(dir))
            {
                foreach (var path in Directory.EnumerateFiles(dir, "*.psx"))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!seen.Add(Path.GetFullPath(path)))
                    {
                        continue;
                    }

                    if (!IsPsxBankCandidate(Path.GetFileNameWithoutExtension(path), charStem))
                    {
                        continue;
                    }

                    var bankSource = new FileSystemAssetSource(path);
                    var remap = CreatePsxBoneRemap(bankSource, skinSource, boneCount);
                    results.AddRange(PsxAnimationBank.CreateProbes(bankSource, boneCount, boneRemap: remap));
                }
            }

            return;
        }

        if (skinSource is not ArchiveAssetSource archiveSource)
        {
            return;
        }

        foreach (var entry in archiveSource.Backend.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsPsxAnimationBankFileName(entry.Name))
            {
                continue;
            }

            if (entry.Name.Equals(archiveSource.EntryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!IsPsxBankCandidate(Path.GetFileNameWithoutExtension(entry.Name), charStem))
            {
                continue;
            }

            var bankSource = new ArchiveAssetSource(archiveSource.Backend, entry);
            var remap = CreatePsxBoneRemap(bankSource, skinSource, boneCount);
            results.AddRange(PsxAnimationBank.CreateProbes(bankSource, boneCount, boneRemap: remap));
        }
    }

    /// <summary>
    ///     Sibling banks worth probing for a character: anything anim-named plus
    ///     the character's companion-library stems. Banks without an anim table
    ///     yield zero probes, so a broad-ish filter only costs parse time.
    /// </summary>
    private static bool IsPsxBankCandidate(string bankStem, string charStem)
    {
        if (bankStem.Contains("anim", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return PsxTextureProviderFactory.GetCompanionLibraryStems(charStem)
            .Any(candidate => candidate.Equals(bankStem, StringComparison.OrdinalIgnoreCase));
    }

    private static void AddFromDirectory(
        string root,
        int? skeletonBoneCount,
        HashSet<string> seen,
        List<AnimationProbe> results,
        CancellationToken ct)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsAnimFileName(path))
            {
                continue;
            }

            if (!seen.Add(Path.GetFullPath(path)))
            {
                continue;
            }

            var source = new FileSystemAssetSource(path);
            var probe = TryProbe(source, Path.GetFileName(path), skeletonBoneCount);
            if (probe != null)
            {
                results.Add(probe);
            }
        }
    }

    private static void AddPsxBanksFromDirectory(
        string root,
        int? skeletonBoneCount,
        AssetSource? targetCharacterSource,
        HashSet<string> seen,
        List<AnimationProbe> results,
        CancellationToken ct)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(root, "*.psx", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var fullPath = Path.GetFullPath(path);
            if (!seen.Add(fullPath))
            {
                continue;
            }

            var source = new FileSystemAssetSource(path);
            var remap = CreatePsxBoneRemap(source, targetCharacterSource, skeletonBoneCount);
            results.AddRange(PsxAnimationBank.CreateProbes(
                source, skeletonBoneCount, boneRemap: remap));
        }
    }

    private static PsxAnimationBoneRemap? CreatePsxBoneRemap(
        AssetSource source,
        AssetSource? targetCharacterSource,
        int? skeletonBoneCount)
    {
        if (targetCharacterSource == null || !skeletonBoneCount.HasValue)
        {
            return null;
        }

        return PsxAnimationBoneMap.TryCreate(
            source, targetCharacterSource, skeletonBoneCount.Value, out _);
    }

    private static AnimationProbe? TryProbe(
        AssetSource source, string displayName, int? skeletonBoneCount)
    {
        try
        {
            var data = source.ReadBytes();
            var probe = Thps4PcDatAnimationFile.IsCandidateFileName(displayName)
                ? Thps4PcDatAnimationFile.TryProbeExact(data)
                : SkaFile.TryProbe(data);
            if (probe == null)
            {
                return null;
            }

            var boneCount = probe.BoneCount;
            if (source is ArchiveAssetSource archiveSource)
            {
                // Archive candidates must be fully decodable before the GUI lists
                // them. In particular, a header-only probe cannot reveal that a
                // compressed Xen clip needs a missing or ambiguous table pair.
                // This also derives THPS3's implicit track count.
                var table = SkaFile.RequiresCompressionTable(data)
                    ? SkaArchiveCompressionTableResolver.TryResolve(archiveSource)
                    : null;
                var animation = Thps4PcDatAnimationFile.IsCandidateFileName(displayName)
                    ? Thps4PcDatAnimationFile.ParseExact(data, table)
                    : SkaFile.ParseExportableCharacterAnimation(data, table);
                if (animation == null)
                {
                    return null;
                }

                boneCount = animation.BoneTracks.Length;
            }

            // Bone-count match: only flag mismatched when both counts are known.
            var matches = !skeletonBoneCount.HasValue
                          || !boneCount.HasValue
                          || boneCount.Value == skeletonBoneCount.Value;

            return new AnimationProbe(
                source,
                displayName,
                probe.Duration,
                boneCount,
                matches);
        }
        catch
        {
            // Corrupt or unsupported file — skip silently so the user's list
            // doesn't get spammed by every failed probe.
            return null;
        }
    }
}
