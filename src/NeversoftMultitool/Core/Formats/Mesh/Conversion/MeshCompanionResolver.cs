using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Lit;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.SceneTex;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Companion-file discovery for mesh conversion: DDX/LIT siblings, texture
///     dictionaries per platform, and PS2 skeleton resolution.
/// </summary>
internal static class MeshCompanionResolver
{
    private const string PsxBankSuffix = "_o.psx";
    private const string PsxTriggerSuffix = "_t.trg";

    private static readonly string[] XbxTexExtensions = [".tex.xbx", ".tex.wpc"];
    private static readonly string[] NgcTexExtensions = [".tex.ngc"];
    private static readonly string[] XbxTexSubdirs = ["TEX", "Textures"];
    private static readonly string[] RwTexExtensions = [".tex"];
    private static readonly string[] RwTexSubdirs = ["TEX", "Textures"];

    /// <summary>
    ///     Classifies a PSX file as a placeable level and resolves its trigger
    ///     stem and model-bank companion, across the engine lineage's naming
    ///     schemes:
    ///     <list type="bullet">
    ///         <item>
    ///             Spider-Man <c>*_g.psx</c> geometry → sibling <c>*_o.psx</c>
    ///             bank, resolved unconditionally (the bank is optional — the
    ///             POWERUP/items layer still runs without it).
    ///         </item>
    ///         <item>
    ///             THPS1/THPS2 <c>*.psx</c> level geometry carries no marker
    ///             suffix, so it qualifies only when both a sibling <c>*_o.psx</c> bank
    ///             AND a <c>*_t.trg</c> trigger file exist. That sibling requirement
    ///             self-excludes the <c>_o</c>/<c>_l</c> companions (they have
    ///             no <c>_o</c> of their own) and standalone character models (which
    ///             have neither companion), so no suffix blocklist is needed.
    ///         </item>
    ///         <item>
    ///             THPS1-3 mode-variant regions <c>&lt;base&gt;_2</c> (two
    ///             player) and <c>&lt;base&gt;_h</c> (H-O-R-S-E) ship NO companions
    ///             under their own stem — the SHARED <c>&lt;base&gt;_t.trg</c>
    ///             spools them by name (RESTART <c>SpoolEnv</c>), and the bank is
    ///             the reduced two-player <c>&lt;base&gt;_o2.psx</c>, THPS3's
    ///             <c>&lt;base&gt;2o.psx</c>, or the 8.3-squeezed spelling
    ///             <c>&lt;base&gt;o2.psx</c> (THPS1 final
    ///             ships skjamo2/skmallo2/skroso2 but sksf_o2; THPS2 always keeps
    ///             the underscore). Both variants run two-player and fall back
    ///             to the one-player <c>&lt;base&gt;_o.psx</c> only when no reduced
    ///             bank ships (skburn_t's AUTOEXEC2 sets SkBurn_O;
    ///             skschl/skvans/skware ship no AUTOEXEC2 at all).
    ///         </item>
    ///     </list>
    ///     The bank object table is the same placed-layer convention in both
    ///     families (authored world positions, div 2.25), and both ship v2.x TRGs
    ///     whose PLATFORM nodes reference bank models — verified coincident with
    ///     the bank instances (THPS1 24/30, THPS2 12/17 at δ≈0).
    /// </summary>
    internal static bool TryResolvePsxLevelCompanions(
        AssetSource source,
        string fileName,
        out PsxLevelCompanions companions)
    {
        companions = default;
        if (!Path.GetExtension(fileName).Equals(".psx", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);

        if (stem.Length > 2 && stem.EndsWith("_g", StringComparison.OrdinalIgnoreCase))
        {
            var levelStem = stem[..^2];
            companions = new PsxLevelCompanions(levelStem, levelStem + PsxBankSuffix, true);
            return true;
        }

        if (source.CompanionExists(stem + PsxBankSuffix)
            && source.CompanionExists(stem + PsxTriggerSuffix))
        {
            companions = new PsxLevelCompanions(stem, stem + PsxBankSuffix, true);
            return true;
        }

        if (TryResolveThpsVariantLevel(source, stem, out companions))
        {
            return true;
        }

        return TryResolveApocalypseLevel(source, stem, out companions);
    }

    /// <summary>
    ///     Classifies a PSX file as an inline level-collision owner without
    ///     changing the narrower object-bank attachment contract above.
    ///     <para>
    ///         A Spider-Man/late-PS1 <c>*_g.psx</c> source qualifies only when
    ///         its same-stem v2.x TRG names that exact geometry through
    ///         <c>SpoolEnv</c>. Six legacy console packages omit that registration
    ///         but ship a same-stem VAB; the Windows port ships no VABs, which
    ///         keeps its byte-identical unregistered <c>zArt_G</c> payload out.
    ///     </para>
    ///     <para>
    ///         Most level sources are already exact
    ///         <see cref="TryResolvePsxLevelCompanions" /> matches. Apocalypse
    ///         is the exception: each level is split across several environment
    ///         files, while its shared object bank must be attached to only one
    ///         primary. The v2.0 TRG authoritatively registers every runtime
    ///         geometry region with opcode <c>0x80 SpoolEnv</c>. A secondary
    ///         chunk therefore qualifies here only when the legacy
    ///         <c>*_obj.psx</c>/<c>*obj.psx</c> convention identifies the family
    ///         and that family's parsed TRG names the source stem exactly.
    ///         THPS1's prototype <c>sub_all</c> region uses this same authored
    ///         convention. Filename shape alone is never sufficient.
    ///     </para>
    ///     <para>
    ///         The shipped warehouse trigger also registers <c>int_1</c>
    ///         through <c>int_3</c>. That one cross-stem ownership relation is
    ///         tried explicitly, but still requires an exact <c>SpoolEnv</c>
    ///         operand; arbitrary <c>int_*</c> files remain rejected.
    ///     </para>
    /// </summary>
    internal static bool TryResolvePsxInlineCollisionLevel(
        AssetSource source,
        string fileName,
        out string levelStem)
    {
        levelStem = string.Empty;
        if (!Path.GetExtension(fileName).Equals(".psx", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Collision belongs to the selected archive entry's level package.
        // ArchiveAssetSource deliberately permits a unique archive-wide
        // basename fallback for general companion discovery, but that would
        // let a bank/TRG in another directory confer level identity here.
        // Scope only this classifier; object-bank attachment keeps its
        // existing, broader ArchiveAssetSource semantics.
        var identitySource = source is ArchiveAssetSource archiveSource
            ? new SameDirectoryArchiveAssetSource(archiveSource)
            : source;

        var sourceStem = Path.GetFileNameWithoutExtension(fileName);
        if (sourceStem.Length > 2
            && sourceStem.EndsWith("_g", StringComparison.OrdinalIgnoreCase))
        {
            var geometryLevelStem = sourceStem[..^2];
            var trigger = PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(
                identitySource, geometryLevelStem);
            if (trigger is { VersionMajor: 2, VersionMinor: 0 or 1 }
                && (HasExactSpoolEnvironmentRegistration(trigger, sourceStem)
                    // Six legacy PS1/DC packages omit or mismatch the
                    // registration, but pair a valid same-stem v2.x TRG with a
                    // same-stem VAB. The Windows port ships no VABs, so this
                    // compatibility partition retains those proven console
                    // levels without promoting its byte-identical unregistered
                    // zArt_G payload.
                    || identitySource.CompanionExists(geometryLevelStem + ".vab")))
            {
                levelStem = geometryLevelStem;
                return true;
            }

            return false;
        }

        var candidateOwners = new List<string> { sourceStem };
        var separator = sourceStem.LastIndexOf('_');
        var sameStemOwner = separator > 0 && separator < sourceStem.Length - 1
            ? sourceStem[..separator]
            : string.Empty;
        if (sameStemOwner.Length > 0)
        {
            candidateOwners.Add(sameStemOwner);
        }

        const string warehouseInteriorStem = "int";
        const string warehouseLevelStem = "wh";
        if (sameStemOwner.Equals(warehouseInteriorStem, StringComparison.OrdinalIgnoreCase))
        {
            candidateOwners.Add(warehouseLevelStem);
        }

        var v20FamilyFound = false;
        foreach (var candidateOwner in candidateOwners.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var match = MatchV20ObjectBankEnvironment(identitySource, candidateOwner, sourceStem);
            if (match == V20EnvironmentMatch.Registered)
            {
                levelStem = candidateOwner;
                return true;
            }

            v20FamilyFound |= match == V20EnvironmentMatch.Unregistered;
        }

        // For a v2.0 *_obj family the TRG's SpoolEnv list is stronger evidence
        // than the object-owner heuristic. In particular, death.psx and
        // war.psx are 0x7E SpoolIn actor supers; only death_1 and war_1..5 are
        // 0x80 SpoolEnv regions. Do not let their bare bank-owner names fall
        // back into collision merely because they own the shared object layer.
        if (v20FamilyFound)
        {
            return false;
        }

        if (!TryResolvePsxLevelCompanions(identitySource, fileName, out var companions))
        {
            return false;
        }

        levelStem = companions.LevelStem;
        return true;
    }

    private static V20EnvironmentMatch MatchV20ObjectBankEnvironment(
        AssetSource source,
        string levelStem,
        string sourceStem)
    {
        if (!TryGetApocalypseBankName(source, levelStem, out _))
        {
            return V20EnvironmentMatch.NotFamily;
        }

        var trigger = PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(
            source, levelStem);
        if (trigger == null)
        {
            return source.CompanionExists(levelStem + PsxTriggerSuffix)
                ? V20EnvironmentMatch.Unregistered
                : V20EnvironmentMatch.NotFamily;
        }

        if (trigger is not { VersionMajor: 2, VersionMinor: 0 })
        {
            return V20EnvironmentMatch.NotFamily;
        }

        return HasExactSpoolEnvironmentRegistration(trigger, sourceStem)
            ? V20EnvironmentMatch.Registered
            : V20EnvironmentMatch.Unregistered;
    }

    private static bool HasExactSpoolEnvironmentRegistration(
        TrgFile? trigger,
        string sourceStem)
    {
        if (trigger is not { VersionMajor: 2, VersionMinor: 0 or 1 })
        {
            return false;
        }

        const int spoolEnvironmentOpcode = 0x80;
        return trigger.Nodes
            .Where(static node => node.Commands != null)
            .SelectMany(static node => node.Commands!)
            .Any(command =>
                command is { Opcode: spoolEnvironmentOpcode, Args: [string registeredStem, ..] }
                && registeredStem.Equals(sourceStem, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Resolves the one Spider-Man v2.1 edge case where an authored
    ///     environment uses another environment's object bank for its
    ///     background models. This is deliberately narrower than ordinary
    ///     level-object discovery: the selected <c>*_g.psx</c> must own a
    ///     unique same-directory, same-stem TRG; that TRG must register the
    ///     exact geometry through <c>SpoolEnv</c>; and its AUTOEXEC must select
    ///     one unique bank different from the ordinary same-stem
    ///     <c>*_o.psx</c>. The caller consumes only the bank objects joined by
    ///     <c>BackgroundCreate</c>, never its props or pickups.
    /// </summary>
    internal static bool TryResolvePsxAlternateAuthoredSkyBank(
        AssetSource source,
        string fileName,
        string ordinaryBankCompanionName,
        out PsxAlternateAuthoredSkyBank resolution,
        CancellationToken cancellationToken = default)
    {
        resolution = default;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Path.GetExtension(fileName).Equals(".psx", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var requestedBasename = Path.GetFileName(fileName);
            var selectedBasename = source switch
            {
                ArchiveAssetSource archive => ArchiveEntryBasename(archive.Entry.Name),
                _ when source.FileSystemPath is { } sourcePath => Path.GetFileName(sourcePath),
                _ => Path.GetFileName(source.EntryName)
            };
            if (!requestedBasename.Equals(selectedBasename, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var sourceStem = Path.GetFileNameWithoutExtension(fileName);
            if (sourceStem.Length <= 2
                || !sourceStem.EndsWith("_g", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var levelStem = sourceStem[..^2];
            if (!IsPsxRuntimeIdentifier(sourceStem)
                || !TryReadUniqueSameOwnerCompanion(
                    source,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        levelStem + PsxTriggerSuffix
                    },
                    out var triggerCompanion,
                    cancellationToken))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            TrgFile trigger;
            using (var stream = new MemoryStream(triggerCompanion.Bytes, false))
            using (var reader = new BinaryReader(stream))
            {
                trigger = TrgFile.Parse(reader, triggerCompanion.Name);
            }

            if (trigger is not { VersionMajor: 2, VersionMinor: 1 }
                || !HasExactSpoolEnvironmentRegistration(trigger, sourceStem)
                || !PsxTrgBootScript.TryResolveBank(
                    trigger, false, out var selection)
                || !selection.NamesBank
                || !IsPsxRuntimeIdentifier(selection.BankName))
            {
                return false;
            }

            var authoredBankName = selection.BankName + ".psx";
            if (authoredBankName.Equals(
                    Path.GetFileName(ordinaryBankCompanionName),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var acceptedBankNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                authoredBankName
            };
            if (!TryReadUniqueSameOwnerCompanion(
                    source,
                    acceptedBankNames,
                    out var bankCompanion,
                    cancellationToken))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            resolution = new PsxAlternateAuthoredSkyBank(
                trigger,
                bankCompanion.Name,
                bankCompanion.Bytes);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or InvalidDataException
                                       or ArgumentException
                                       or NotSupportedException
                                       or OverflowException
                                       or IndexOutOfRangeException
                                       or KeyNotFoundException
                                       or InvalidOperationException
                                       or FormatException)
        {
            // This is an optional background layer. An inaccessible, ambiguous,
            // or malformed owner is absence of proof, not permission to guess.
            return false;
        }
    }

    /// <summary>
    ///     Selects exactly one path from a pre-bounded owner directory. Kept
    ///     independently testable because Windows cannot create case-only
    ///     duplicate filenames, while extracted console trees on other hosts
    ///     can. Multiple matching names are ambiguous and fail closed.
    /// </summary>
    internal static string? SelectUniqueOwnedPsxCompanionPath(
        IEnumerable<string> candidates,
        IReadOnlySet<string> acceptedBasenames,
        CancellationToken cancellationToken = default)
    {
        string? match = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!acceptedBasenames.Contains(Path.GetFileName(candidate)))
            {
                continue;
            }

            if (match != null)
            {
                return null;
            }

            match = candidate;
        }

        return match;
    }

    private static bool TryReadUniqueSameOwnerCompanion(
        AssetSource source,
        HashSet<string> acceptedBasenames,
        out OwnedPsxCompanion companion,
        CancellationToken cancellationToken)
    {
        companion = default;
        cancellationToken.ThrowIfCancellationRequested();

        if (source.FileSystemPath is { } sourcePath)
        {
            var sourceDirectory = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
            if (sourceDirectory == null)
            {
                return false;
            }

            // Enumerating the exact owner directory is intentional: a missing,
            // inaccessible, or case-ambiguous owner must fail closed. Do not use
            // Directory.Exists as a proxy for accessibility.
            var match = SelectUniqueOwnedPsxCompanionPath(
                Directory.EnumerateFiles(sourceDirectory),
                acceptedBasenames,
                cancellationToken);
            if (match == null)
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            companion = new OwnedPsxCompanion(
                Path.GetFileName(match),
                File.ReadAllBytes(match));
            return true;
        }

        if (source is not ArchiveAssetSource archiveSource)
        {
            return TryReadUniqueListedCompanion(source, acceptedBasenames, out companion, cancellationToken);
        }

        var selectedDirectory = ArchiveEntryDirectory(archiveSource.Entry);
        ArchiveEntry? matchedEntry = null;
        foreach (var entry in archiveSource.Backend.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!acceptedBasenames.Contains(ArchiveEntryBasename(entry.Name))
                || !ArchiveEntryDirectory(entry).Equals(
                    selectedDirectory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedEntry != null)
            {
                return false;
            }

            matchedEntry = entry;
        }

        if (matchedEntry == null)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        companion = new OwnedPsxCompanion(
            ArchiveEntryBasename(matchedEntry.Name),
            archiveSource.Backend.ReadEntryBytes(matchedEntry));
        return true;
    }

    /// <summary>
    ///     The same unique-owner read for a source that lists its folder itself (a tile's observed source): it lists
    ///     only the names ending in an accepted name, and every exact match counts, so a case-only duplicate is
    ///     ambiguous and fails closed as on disk.
    /// </summary>
    private static bool TryReadUniqueListedCompanion(
        AssetSource source,
        HashSet<string> acceptedBasenames,
        out OwnedPsxCompanion companion,
        CancellationToken cancellationToken)
    {
        companion = default;
        string? match = null;
        foreach (var accepted in acceptedBasenames)
        {
            foreach (var name in source.ListCompanions(accepted))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!acceptedBasenames.Contains(name))
                {
                    continue;
                }

                if (match != null)
                {
                    return false;
                }

                match = name;
            }
        }

        if (match == null || source.TryReadCompanion(match) is not { } bytes)
        {
            return false;
        }

        companion = new OwnedPsxCompanion(match, bytes);
        return true;
    }

    private static bool IsPsxRuntimeIdentifier(string value)
    {
        return value.Length is > 0 and <= 128
               && value.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    private static string ArchiveEntryDirectory(ArchiveEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.Directory))
        {
            return entry.Directory.Replace('\\', '/').Trim('/');
        }

        var normalized = entry.Name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? string.Empty : normalized[..separator].Trim('/');
    }

    internal static string ArchiveEntryBasename(string name)
    {
        var separator = name.LastIndexOfAny(['/', '\\']);
        return separator < 0 ? name : name[(separator + 1)..];
    }

    /// <summary>
    ///     THPS1-3 mode variants — <c>&lt;base&gt;_2</c> (two player) and
    ///     <c>&lt;base&gt;_h</c> (H-O-R-S-E) — are alternate geometry regions of
    ///     <c>&lt;base&gt;</c>, spooled by the SHARED <c>&lt;base&gt;_t.trg</c>.
    ///     The bank comes from that TRG's BOOT script, exactly as the engine
    ///     picks it (see <see cref="PsxTrgBootScript" />): both variants run as
    ///     two-player, so an AUTOEXEC2 node REPLACES the one-player AUTOEXEC, and
    ///     a boot script naming no <c>SetObjFile</c> means the region genuinely
    ///     has NO bank. That is the faithful result for THPS1/THPS2
    ///     <c>skdown_2</c>/<c>skdown_h</c> and THPS2
    ///     <c>skbul_2</c>/<c>skmar_2</c>/<c>skven_2</c>, whose on-disc <c>o2</c>
    ///     banks are never referenced — the reported over-placement.
    ///     Reading the TRG also spells the bank exactly (<c>skjamo2</c>,
    ///     <c>SkMallo2</c>, <c>SkRosO2</c>, <c>SkSF_O2</c>, …), retiring the
    ///     <c>_o2</c>-vs-<c>o2</c> spelling table, and it corrects this comment's
    ///     previous claim that HORSE runs the one-player bank: HORSE is
    ///     <c>GGame == 7</c>, which <c>LaunchTheDamnGame</c> launches with
    ///     <c>GNumberOfPlayers == 2</c>, so <c>skros_h</c> takes <c>SkRosO2</c>
    ///     and <c>skdown_h</c> takes none.
    ///     The filename candidates remain ONLY as a fallback for a variant whose
    ///     TRG will not parse or carries no boot script at all. The Apocalypse
    ///     chunk files (<c>city_2.psx</c> etc.) fall through unchanged: no
    ///     THPS-style <c>*_o.psx</c>/<c>*o2.psx</c> exists there.
    /// </summary>
    private static bool TryResolveThpsVariantLevel(
        AssetSource source,
        string stem,
        out PsxLevelCompanions companions)
    {
        companions = default;
        if (stem.Length <= 2)
        {
            return false;
        }

        var isTwoPlayer = stem.EndsWith("_2", StringComparison.OrdinalIgnoreCase);
        var isHorse = stem.EndsWith("_h", StringComparison.OrdinalIgnoreCase);
        if (!isTwoPlayer && !isHorse)
        {
            return false;
        }

        var baseStem = stem[..^2];
        if (!source.CompanionExists(baseStem + PsxTriggerSuffix))
        {
            return false;
        }

        // Apocalypse GEOMETRY CHUNKS (city_2, grav_2, roof_2 …) are spelled like
        // two-player variants and share a <base>_t.trg whose boot script does
        // name a bank — so the TRG path below would happily attach that shared
        // bank to every chunk of the level, the exact per-chunk duplication
        // TryResolveApocalypseLevel exists to prevent by attaching it to ONE
        // primary. The bank naming tells the families apart: Apocalypse uses
        // <base>_obj.psx, THPS uses <base>_o.psx / o2. Previously the filename
        // rule excluded these implicitly, by finding no THPS-style bank.
        if (TryGetApocalypseBankName(source, baseStem, out _))
        {
            return false;
        }

        // Authoritative: what the engine's own boot script names. Both _2 and _h
        // run with GNumberOfPlayers == 2.
        var trg = PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(source, baseStem);
        if (PsxTrgBootScript.TryResolveBank(trg, true, out var selection))
        {
            if (!selection.NamesBank)
            {
                // No bank, faithfully. The level still resolves so its TRG
                // layers (sky backgrounds, POWERUP pickups) still run — only
                // the bank objects are absent, which is what ships.
                companions = new PsxLevelCompanions(baseStem, "", true);
                return true;
            }

            var namedBank = selection.BankName + ".psx";
            if (TryResolveNamedPsxBank(source, namedBank, out var resolvedBank))
            {
                companions = new PsxLevelCompanions(baseStem, resolvedBank, true);
                return true;
            }
        }

        // Fallback only: no parsable TRG / no boot script, or it named a bank
        // this build does not ship.
        string[] bankCandidates =
            [baseStem + "_o2.psx", baseStem + "o2.psx", baseStem + "2o.psx", baseStem + PsxBankSuffix];
        foreach (var bank in bankCandidates)
        {
            if (!TryResolveNamedPsxBank(source, bank, out var resolvedBank))
            {
                continue;
            }

            companions = new PsxLevelCompanions(baseStem, resolvedBank, true);
            return true;
        }

        return false;
    }

    /// <summary>
    ///     Resolves a TRG-authored bank name in both a live hashed HED/WAD and
    ///     an older extracted tree. Late-PS1 HED entries are case-sensitive
    ///     CRCs of lower-case names; before a name was added to the dictionary,
    ///     extraction preserved that entry as <c>XXXXXXXX.dat</c>. Accepting the
    ///     exact hash alias keeps those already-extracted trees usable without
    ///     weakening the boot script's choice or guessing from file contents.
    /// </summary>
    private static bool TryResolveNamedPsxBank(
        AssetSource source,
        string namedBank,
        out string resolvedBank)
    {
        var lowerBank = namedBank.ToLowerInvariant();
        foreach (var candidate in new[] { namedBank, lowerBank }.Distinct(StringComparer.Ordinal))
        {
            if (source.CompanionExists(candidate))
            {
                resolvedBank = candidate;
                return true;
            }

            var hash = BinaryReaderExtensions.Crc32Neversoft(
                Encoding.ASCII.GetBytes(candidate));
            var hashAlias = $"{hash:X8}.dat";
            if (!source.CompanionExists(hashAlias))
            {
                continue;
            }

            resolvedBank = hashAlias;
            return true;
        }

        resolvedBank = string.Empty;
        return false;
    }

    /// <summary>
    ///     Apocalypse levels are split into <c>&lt;base&gt;_&lt;chunk&gt;</c>
    ///     geometry pieces (chunk = a number with an optional letter, e.g.
    ///     <c>city_8a</c>) plus an optional bare <c>&lt;base&gt;.psx</c>, sharing a
    ///     model bank named <c>&lt;base&gt;_obj.psx</c> or (older, no separator)
    ///     <c>&lt;base&gt;obj.psx</c> and a <c>&lt;base&gt;_t.trg</c> trigger. The
    ///     bank is attached to exactly ONE primary per level so a batch convert
    ///     does not place the shared bank once per chunk: the bare
    ///     <c>&lt;base&gt;.psx</c> if present, otherwise the first chunk
    ///     (<c>_1</c>/<c>_1a</c>). The PLATFORM/POWERUP layers use the same
    ///     div-2.25 node scale as the other games (see
    ///     <see cref="PsxLevelCompanions" />), verified in-bounds against the
    ///     Apocalypse binary's pickup constructor.
    /// </summary>
    private static bool TryResolveApocalypseLevel(
        AssetSource source,
        string stem,
        out PsxLevelCompanions companions)
    {
        companions = default;

        // Bare primary: the file's own stem carries the bank + trigger.
        if (TryGetApocalypseBankName(source, stem, out var bareBank)
            && source.CompanionExists(stem + PsxTriggerSuffix))
        {
            companions = new PsxLevelCompanions(stem, bareBank, true);
            return true;
        }

        // Chunk primary: <base>_1 / <base>_1a, only when no bare <base>.psx owns
        // the attach (which would double-place the shared bank).
        var separator = stem.LastIndexOf('_');
        if (separator <= 0 || separator == stem.Length - 1)
        {
            return false;
        }

        var chunk = stem[(separator + 1)..];
        if (!IsApocalypseChunkSuffix(chunk)
            || !(chunk is "1" or "1a"))
        {
            return false;
        }

        var baseStem = stem[..separator];
        if (source.CompanionExists(baseStem + ".psx")
            || !TryGetApocalypseBankName(source, baseStem, out var bank)
            || !source.CompanionExists(baseStem + PsxTriggerSuffix))
        {
            return false;
        }

        companions = new PsxLevelCompanions(baseStem, bank, true);
        return true;
    }

    private static bool TryGetApocalypseBankName(AssetSource source, string baseStem, out string bankName)
    {
        if (source.CompanionExists(baseStem + "_obj.psx"))
        {
            bankName = baseStem + "_obj.psx";
            return true;
        }

        if (source.CompanionExists(baseStem + "obj.psx"))
        {
            bankName = baseStem + "obj.psx";
            return true;
        }

        bankName = string.Empty;
        return false;
    }

    /// <summary>A chunk suffix is a run of digits with at most one trailing letter.</summary>
    private static bool IsApocalypseChunkSuffix(string chunk)
    {
        var digits = 0;
        while (digits < chunk.Length && char.IsAsciiDigit(chunk[digits]))
        {
            digits++;
        }

        if (digits == 0)
        {
            return false;
        }

        var rest = chunk.Length - digits;
        return rest == 0 || (rest == 1 && char.IsAsciiLetter(chunk[digits]));
    }

    /// <summary>
    ///     Whether this PSX file is a level whose companions resolve. Callers use
    ///     it both to offer level-object inclusion AND as the "this is a THPS
    ///     bare-stem level" signal that picks fly mode and the walk eye height,
    ///     so a two-player region whose boot script names NO bank still answers
    ///     true: it is every bit as much a level, and it still gets its TRG sky
    ///     and pickup layers (see <see cref="PsxTrgBootScript" />).
    /// </summary>
    internal static bool HasSupportedLevelObjectCompanion(
        AssetSource source,
        string fileName)
    {
        return TryResolvePsxLevelCompanions(source, fileName, out var companions)
               && (companions.BankCompanionName.Length == 0
                   || source.CompanionExists(companions.BankCompanionName));
    }

    /// <summary>Loads the complete eager DDX texture dictionary without materializing a loose companion container.</summary>
    /// <param name="source">The original model source, retained by its existing caller throughout preparation.</param>
    /// <param name="stem">The exact companion basename without its .ddx extension.</param>
    /// <param name="explicitPath">An optional file or directory override, preserving precedence over automatic lookup.</param>
    /// <returns>Independently owned texture arrays keyed by case-insensitive filename stem, or null when absent.</returns>
    /// <exception cref="IOException">Opening or reading a resolved companion fails.</exception>
    /// <exception cref="InvalidDataException">The selected DDX header, table or ranges are malformed.</exception>
    /// <remarks>
    ///     Real paths use the existing stream-backed entry reader and close their local file before return.
    ///     Archive and identity-observed sources retain the original byte fallback. The returned dictionary
    ///     still owns every retained texture payload; this change does not provide lazy texture loading.
    /// </remarks>
    internal static Dictionary<string, byte[]>? LoadDdxCompanion(
        AssetSource source,
        string stem,
        string? explicitPath = null)
    {
        var ddxPath = ResolveExplicitPath(explicitPath, stem, [".ddx"], [])
                      ?? source.TryResolveCompanionPath(stem + ".ddx");
        if (ddxPath != null)
        {
            return DdxArchive.ReadAllEntries(ddxPath);
        }

        var ddxBytes = source.TryReadCompanion(stem + ".ddx");
        return ddxBytes != null ? DdxArchive.ReadAllEntries(ddxBytes) : null;
    }

    /// <summary>Prepares one scoped lazy DDX dictionary without transferring storage ownership to the result document.</summary>
    /// <typeparam name="TResult">The existing independently owned material-preparation result.</typeparam>
    /// <param name="source">The original model source whose archive or browser lease remains retained by the caller.</param>
    /// <param name="stem">The exact companion stem, preserving current single-DDX lookup.</param>
    /// <param name="operation">Synchronous preparation; the dictionary must not escape this callback.</param>
    /// <param name="explicitPath">An optional file/directory override with unchanged precedence.</param>
    /// <param name="cancellationToken">The retained source-generation lifetime.</param>
    /// <returns>The existing prepared result after the owned snapshot has retired.</returns>
    /// <remarks>
    /// Loose cursors capture original TOC-order payloads; archive cursors capture complete input. Custom
    /// sources keep their byte-only fallback; thumbnail observers use the same bounded companion opener
    /// and fingerprint every original companion byte during the complete capture.
    /// This path does not merge an _o archive; existing eager base/_o helpers remain unchanged.
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Create consumes and retires the input on every path; Execute retires the returned cache in finally. Both retain failed cleanup owners on the propagated exception for retry.")]
    internal static TResult WithDdxCompanion<TResult>(AssetSource source, string stem,
        Func<IReadOnlyDictionary<string, byte[]>?, TResult> operation, string? explicitPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        var ddxPath = ResolveExplicitPath(explicitPath, stem, [".ddx"], [])
                      ?? source.TryResolveCompanionPath(stem + ".ddx");
        Stream? ownedInput;
        if (ddxPath is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ownedInput = File.OpenRead(ddxPath);
        }
        else
        {
            ownedInput = source.TryOpenCompanion(stem + ".ddx", long.MaxValue, cancellationToken);
        }
        if (ownedInput is not null)
        {
            return DdxCompanionTextureCache.Create(ownedInput, ddxPath is not null, cancellationToken).Execute(operation);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var result = operation(null);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    internal static List<LitLight>? LoadLitCompanion(AssetSource source, string stem)
    {
        var litBytes = source.TryReadCompanion(stem + ".lit");
        if (litBytes == null)
        {
            return null;
        }

        try
        {
            return LitFile.Parse(litBytes);
        }
        catch
        {
            return null;
        }
    }

    internal static MeshNamedTextureResolver? BuildRwTxdTextureProvider(
        AssetSource source,
        string fileName,
        string? explicitTexturePath = null)
    {
        var bytes = ReadRwTxdCompanion(source, fileName, explicitTexturePath);
        return bytes is null ? null : BuildRwTxdTextureProvider(bytes);
    }

    /// <summary>Reads a DFF companion once and retains raw GS pixels separately from legacy PNG conversion.</summary>
    /// <param name="source">Borrowed input whose current source lease remains with the caller.</param>
    /// <param name="fileName">Original selected occurrence, including existing LOD companion fallback.</param>
    /// <param name="explicitTexturePath">Optional caller-selected dictionary.</param>
    /// <param name="token">Cancellation checked around I/O and during raw decoding.</param>
    /// <returns>Independent pixel owners and the unchanged compatibility provider, with an explicit raw-layout refusal.</returns>
    internal static (MeshNamedTextureResolver? Compatibility, IReadOnlyList<RwPs2NativeTexture> Native, string? Reason)
        BuildRwDffTextureProviders(AssetSource source, string fileName, string? explicitTexturePath, CancellationToken token)
    {
        var (compatibility, original) = BuildRwTextureSources(source, fileName, explicitTexturePath, token);
        if (original is null) return (compatibility, [], null);
        var (textures, reason) = original.Decode(token);
        return (compatibility, textures, reason);
    }

    /// <summary>Opens one original companion for compatibility pixels and optional, bounded native raster decoding.</summary>
    internal static (MeshNamedTextureResolver? Compatibility, RwPs2TextureDictionary? Original)
        BuildRwTextureSources(AssetSource source, string fileName, string? explicitTexturePath, CancellationToken token,
            bool allowWorldMipmaps = false)
    {
        token.ThrowIfCancellationRequested();
        var bytes = ReadRwTxdCompanion(source, fileName, explicitTexturePath);
        token.ThrowIfCancellationRequested();
        if (bytes is null) return (null, null);
        var compatibility = BuildRwTxdTextureProvider(bytes);
        token.ThrowIfCancellationRequested();
        return (compatibility, new RwPs2TextureDictionary(bytes, allowWorldMipmaps));
    }

    /// <summary>Reuses the existing same-name and explicit LOD dictionary search without decoding pixels.</summary>
    private static byte[]? ReadRwTxdCompanion(AssetSource source, string fileName, string? explicitTexturePath)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var texBytes = ReadTextureCompanion(source, stem, RwTexExtensions, RwTexSubdirs, explicitTexturePath);
        if (texBytes == null)
        {
            // THPS3 LOD variants (*_LOD00.skn etc., 237 files) ship no same-stem
            // .tex — their textures live in the base model's dictionary in the
            // same directory (verified 237/237 name-resolvable there).
            var baseStem = Regex.Replace(
                stem, @"_LOD\d+$", string.Empty,
                RegexOptions.IgnoreCase);
            if (!string.Equals(baseStem, stem, StringComparison.Ordinal))
            {
                texBytes = ReadTextureCompanion(source, baseStem, RwTexExtensions, RwTexSubdirs, explicitTexturePath);
            }
        }

        return texBytes;
    }

    /// <summary>Builds the unchanged first-name compatibility lookup and its legacy normalized PNG projection.</summary>
    internal static MeshNamedTextureResolver? BuildRwTxdTextureProvider(byte[] texBytes)
    {
        var txdResult = RwTxdFile.Parse(texBytes);
        if (!txdResult.Success)
        {
            return null;
        }

        var lookup = new Dictionary<string, Ps2Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var tex in txdResult.Textures.Where(static tex => tex is { Pixels: not null, Name: not null }))
        {
            lookup.TryAdd(tex.Name!, tex);
        }

        return textureName =>
        {
            if (!lookup.TryGetValue(textureName, out var tex))
            {
                var extIdx = textureName.LastIndexOf('.');
                if (extIdx <= 0 || !lookup.TryGetValue(textureName[..extIdx], out tex))
                {
                    return null;
                }
            }

            return ImageWriter.WritePngToMemory(tex.Width, tex.Height, tex.Pixels!);
        };
    }

    /// <summary>
    ///     THAW GC material passes reference textures by ORDER in the companion
    ///     .tex.ngc dictionary; the parser stores index+1 in TextureChecksum.
    /// </summary>
    internal static NgcSceneTextureBank? BuildNgcSceneTextureBank(AssetSource source, string stem,
        string? explicitTexturePath = null, bool useArchiveTextureParent = false,
        NgcWiiMaterialBindings? bindings = null)
    {
        var texBytes = ReadTextureCompanion(source, stem, NgcTexExtensions, XbxTexSubdirs, explicitTexturePath,
            useNintendoArchiveParent: useArchiveTextureParent);
        return texBytes is null ? null : NgcSceneTextureBank.TryOpen(texBytes, bindings);
    }

    internal static MeshChecksumTextureResolver? BuildXbxSceneTextureProvider(
        AssetSource source,
        string stem,
        string? explicitTexturePath = null)
    {
        var isThps4PcDat = Thps4PcDatSceneFile.IsCandidateFileName(source.EntryName);
        string[] extensions = isThps4PcDat ? [Thps4PcDatTextureFile.Suffix] : XbxTexExtensions;
        var texBytes = ReadTextureCompanion(source, stem, extensions, XbxTexSubdirs, explicitTexturePath);
        if (texBytes == null)
        {
            return null;
        }

        return DecodeXbxSceneTextureProvider(texBytes, isThps4PcDat);
    }

    /// <summary>Decodes the exact texture bank already selected by a retained level owner, without companion fallback.</summary>
    /// <param name="texture">The original physical or archive texture source, borrowed through decoding.</param>
    /// <param name="token">Cancels before and after source reading and texture decoding.</param>
    /// <returns>A resolver owning decoded pixels, or null for an unsupported texture bank.</returns>
    internal static MeshChecksumTextureResolver? BuildXbxSceneTextureProvider(AssetSource texture, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bytes = texture.ReadBytes();
        token.ThrowIfCancellationRequested();
        var result = DecodeXbxSceneTextureProvider(bytes, false);
        token.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Uses the existing Xbox/PC texture dialects and first-authored checksum policy for an owned byte array.</summary>
    /// <param name="texBytes">The complete selected original bank.</param>
    /// <param name="isThps4PcDat">Whether the caller selected the distinct THPS4 Windows format.</param>
    /// <returns>A resolver owning decoded pixels, or null when decoding fails.</returns>
    private static MeshChecksumTextureResolver? DecodeXbxSceneTextureProvider(byte[] texBytes, bool isThps4PcDat)
    {
        var texResult = isThps4PcDat
            ? Thps4PcDatTextureFile.Parse(texBytes)
            : XbxTexFile.Parse(texBytes);
        if (!isThps4PcDat && !texResult.Success)
        {
            texResult = ThawTexFile.Parse(texBytes);
        }

        if (!texResult.Success)
        {
            return null;
        }

        var cache = new Dictionary<uint, Ps2Texture>();
        foreach (var tex in texResult.Textures)
        {
            if (tex.Pixels != null)
            {
                cache.TryAdd(tex.Checksum, tex);
            }
        }

        return CreateXbxTextureResolver(cache);
    }

    internal static MeshChecksumTextureResolver CreateXbxTextureResolver(IReadOnlyDictionary<uint, Ps2Texture> textures)
    {
        return checksum =>
        {
            if (!textures.TryGetValue(checksum, out var tex) || tex.Pixels == null)
            {
                return null;
            }

            return ImageWriter.WritePngToMemory(tex.Width, tex.Height, tex.Pixels);
        };
    }

    /// <summary>
    ///     Resolves the exact same-directory texture dictionary owned by a strict
    ///     THAW Xbox 360 skin. Loose skins use
    ///     <c>name.skin.xen -&gt; name.tex.xen</c>; skins extracted from a PAK use
    ///     <c>name.skin.skin.xen -&gt; name.tex.stex.xen</c>. No explicit path,
    ///     subdirectory search, archive-wide basename fallback, or nearest-entry
    ///     heuristic participates in this proof-bound route.
    /// </summary>
    internal static MeshChecksumTextureResolver? BuildThawXenSkinTextureProvider(
        AssetSource source,
        string skinFileName)
    {
        var selectedName = ArchiveEntryBasename(skinFileName);
        if (!selectedName.Equals(
                ArchiveEntryBasename(source.EntryName),
                StringComparison.OrdinalIgnoreCase)
            || !TryGetThawXenSkinTextureCompanionName(
                selectedName,
                out var companionName))
        {
            return null;
        }

        try
        {
            var bytes = source switch
            {
                FileSystemAssetSource => source.TryReadCompanion(companionName),
                ArchiveAssetSource archive =>
                    archive.TryReadSameDirectoryCompanion(companionName),
                _ => null
            };
            if (bytes == null
                || !NextGenTexFile.TryProbe(bytes, out var isPs3, out _)
                || isPs3)
            {
                return null;
            }

            return NextGenSkinTextures.FromDecoded(NextGenTexFile.Parse(bytes));
        }
        catch (Exception ex) when (ex is IOException
                                       or InvalidDataException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException
                                       or OverflowException)
        {
            // Texture enrichment is optional. Missing access or malformed path
            // state must leave the otherwise-valid strict skin untextured.
            return null;
        }
    }

    internal static bool TryGetThawXenSkinTextureCompanionName(
        string skinFileName,
        out string companionName)
    {
        const string packagedSkinSuffix = ".skin.skin.xen";
        const string looseSkinSuffix = ".skin.xen";

        companionName = string.Empty;
        var name = ArchiveEntryBasename(skinFileName);
        if (name.EndsWith(packagedSkinSuffix, StringComparison.OrdinalIgnoreCase))
        {
            if (name.Length == packagedSkinSuffix.Length)
            {
                return false;
            }

            companionName = name[..^packagedSkinSuffix.Length] + ".tex.stex.xen";
            return true;
        }

        if (!name.EndsWith(looseSkinSuffix, StringComparison.OrdinalIgnoreCase)
            || name.Length == looseSkinSuffix.Length)
        {
            return false;
        }

        companionName = name[..^looseSkinSuffix.Length] + ".tex.xen";
        return true;
    }

    /// <summary>
    ///     Resolves a PSX model's texture checksums: the file's own records
    ///     first, then the texture libraries its level's trigger script loads
    ///     ahead of it (<see cref="PsxTriggerTextureLibraries" />, in load
    ///     order, because the engine's single texture table keeps the first
    ///     upload of a checksum), then the file-name candidates of
    ///     <see cref="PsxTextureProviderFactory.GetCompanionLibraryStems" /> as
    ///     the fallback when no trigger names a library, then
    ///     <paramref name="additionalLibraryNames" />.
    /// </summary>
    /// <param name="source">The source whose folder holds the model and its companions.</param>
    /// <param name="fileName">The model file the checksums belong to (the source itself or a companion of it).</param>
    /// <param name="psxData">The model file's bytes.</param>
    /// <param name="additionalLibraryNames">Explicit fallback libraries (N-Gage startup state).</param>
    internal static MeshChecksumTextureResolver BuildPsxTextureProvider(
        AssetSource source,
        string fileName,
        byte[] psxData,
        IReadOnlyList<string>? additionalLibraryNames = null)
    {
        var meshLabel = fileName;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var libraries = new List<(byte[] Bytes, string Label)>();

        // The trigger's own load order comes first: the engine never derives
        // a library from a file name (dem4_g's textures live in the L5A5_L
        // its trigger loads, and lfa1_o's in the LFA1x_L of each lfa1x_t).
        foreach (var libraryName in PsxTriggerTextureLibraries.FindLibraryNames(source, fileName))
        {
            AddLibrary(libraryName);
        }

        // Sibling texture libraries per the same candidate rules as
        // PsxTextureProviderFactory (retail *_g/_l pairs, proto {stem}_l /
        // base _l / shared skatelib+sub_lib).
        foreach (var candidate in PsxTextureProviderFactory.GetCompanionLibraryStems(stem))
        {
            AddLibrary(candidate + ".psx");
        }

        // Explicit N-Gage startup state names the selected boot script's whole
        // spool list (SkRosO2 -> SpoolIn SkRos_L). These exact, revision-gated
        // registrations stay fallback-only, after the trigger and file-name
        // libraries above.
        if (additionalLibraryNames != null)
        {
            foreach (var libraryName in additionalLibraryNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                AddLibrary(libraryName);
            }
        }

        // THPS1's selected skateboard equipment is stored separately from the
        // character PSX. The 16x16 w_*.bmp wheel and 32x16 wt*.bmp truck art
        // carry the authored magenta cutout that is absent from several embedded
        // character palettes. Only board-subtree material hashes may consume the
        // masks, so unrelated textures of the same dimensions remain untouched.
        var boardEquipmentHashes = FindPsxBoardEquipmentTextureHashes(psxData);
        var equipmentMasks = new List<byte[]>(2);
        if (boardEquipmentHashes.Count > 0)
        {
            var wheelMask = source.TryReadCompanion("w_blue01.bmp");
            if (wheelMask != null)
            {
                equipmentMasks.Add(wheelMask);
            }

            var truckMask = source.TryReadCompanion("wtblue01.bmp");
            if (truckMask != null)
            {
                equipmentMasks.Add(truckMask);
            }
        }

        return hash =>
        {
            var result = PsxLibrary.ExtractTextureByHash(
                psxData,
                hash,
                meshLabel,
                preserveRuntimeSemiTransparency: true);
            var origin = psxData;
            for (var i = 0; result == null && i < libraries.Count; i++)
            {
                origin = libraries[i].Bytes;
                result = PsxLibrary.ExtractTextureByHash(
                    libraries[i].Bytes,
                    hash,
                    libraries[i].Label,
                    preserveRuntimeSemiTransparency: true);
            }

            if (result == null)
            {
                return null;
            }

            var (rgba, width, height) = result.Value;
            var pngBytes = ImageWriter.WritePngToMemory(width, height, rgba);
            // The N-Gage level route reads this texture's CLUT and texels again (PsxTextureOriginTable).
            PsxTextureOriginTable.Remember(pngBytes, origin, hash);
            if (!boardEquipmentHashes.Contains(hash))
            {
                return pngBytes;
            }

            foreach (var mask in equipmentMasks)
            {
                var masked = MeshTextureHelper.ApplyExternalMagentaMask(pngBytes, mask);
                if (masked.Applied)
                {
                    return masked.Bytes;
                }
            }

            return pngBytes;
        };

        // Each library is searched once, at its first (earliest-loaded) place.
        void AddLibrary(string libraryName)
        {
            if (libraries.Any(library => library.Label.Equals(libraryName, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var bytes = source.TryReadCompanion(libraryName);
            if (bytes != null)
            {
                libraries.Add((bytes, libraryName));
            }
        }
    }

    private static HashSet<uint> FindPsxBoardEquipmentTextureHashes(byte[] psxData)
    {
        try
        {
            var psxFile = PsxMeshFile.Parse(psxData);
            if (psxFile == null || psxFile.Objects.Count == 0)
            {
                return [];
            }

            var equipmentObjects = new HashSet<int>();
            for (var meshIndex = 0; meshIndex < psxFile.Meshes.Count; meshIndex++)
            {
                var meshName = PsxGeometryHelpers.ResolvePsxMeshName(psxFile, meshIndex);
                if (!meshName.Equals("board", StringComparison.OrdinalIgnoreCase) &&
                    !meshName.EndsWith("_board", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                for (var objectIndex = 0; objectIndex < psxFile.Objects.Count; objectIndex++)
                {
                    if (psxFile.Objects[objectIndex].MeshIndex == meshIndex)
                    {
                        equipmentObjects.Add(objectIndex);
                    }
                }
            }

            if (equipmentObjects.Count == 0)
            {
                return [];
            }

            // Wheel objects are children of the board object. Walk to a fixed
            // point rather than assuming the bone/mesh order (Hawk and Muska
            // use different orders, and Muska combines both wheels in one mesh).
            var added = true;
            while (added)
            {
                added = false;
                for (var objectIndex = 0; objectIndex < psxFile.Objects.Count; objectIndex++)
                {
                    var parent = psxFile.Objects[objectIndex].ParentIndex;
                    if (parent < 0 || !equipmentObjects.Contains(parent))
                    {
                        continue;
                    }

                    added |= equipmentObjects.Add(objectIndex);
                }
            }

            var hashes = new HashSet<uint>();
            foreach (var objectIndex in equipmentObjects)
            {
                var meshIndex = psxFile.Objects[objectIndex].MeshIndex;
                if (meshIndex >= psxFile.Meshes.Count)
                {
                    continue;
                }

                foreach (var face in psxFile.Meshes[meshIndex].Faces)
                {
                    if (face.IsTextured && face.TextureHash != 0)
                    {
                        hashes.Add(face.TextureHash);
                    }
                }
            }

            return hashes;
        }
        catch
        {
            return [];
        }
    }

    internal static MeshChecksumTextureResolver? BuildPs2TextureProvider(
        byte[]? textureBytes,
        bool preferZoneTex = false)
    {
        if (textureBytes == null)
        {
            return null;
        }

        var texResult = Ps2TexFile.Parse(textureBytes);
        // The THAW zone-family TEX and the skin-companion scene TEX share a
        // version-6 header AND each parser false-accepts the other's layout
        // (measured 2026-08-19: IsThawZoneTex claims all 332 skin companions,
        // and ThawSceneTexFile "succeeded" on z_mainmenu_net's zone dictionary
        // while scrambling 84 textures — C2/D2). Bytes cannot decide, so the
        // CALLER's context does: offset-named pak MDLs ride zone dictionaries
        // (preferZoneTex: true), skin/scene conversions ride the DMA-REF-
        // verified scene decoder (default).
        if (!texResult.Success && preferZoneTex && ThawZoneTexFile.IsThawZoneTex(textureBytes))
        {
            texResult = new Ps2TexResult(ThawZoneTexFile.DecodeAllFromFile(textureBytes));
        }

        if (!texResult.Success)
        {
            texResult = ThawSceneTexFile.Parse(textureBytes);
        }

        if (!texResult.Success && ThawZoneTexFile.IsThawZoneTex(textureBytes))
        {
            texResult = new Ps2TexResult(ThawZoneTexFile.DecodeAllFromFile(textureBytes));
        }

        if (!texResult.Success)
        {
            return null;
        }

        var cache = new Dictionary<uint, Ps2Texture>();
        foreach (var tex in texResult.Textures)
        {
            if (tex.Pixels != null)
            {
                cache.TryAdd(tex.Checksum, tex);
            }
        }

        var pngCache = new ConcurrentDictionary<uint, byte[]>();

        return checksum =>
        {
            if (!cache.TryGetValue(checksum, out var tex) || tex.Pixels == null)
            {
                return null;
            }

            return pngCache.GetOrAdd(
                checksum,
                _ => ImageWriter.WritePngToMemory(tex.Width, tex.Height, tex.Pixels));
        };
    }

    internal static Ps2Skeleton? TryLoadPs2Skeleton(
        AssetSource source,
        string stem,
        Ps2SceneSubFormat subFormat,
        string? explicitSkeletonPath = null)
    {
        var explicitPath = ResolveExplicitPath(
            explicitSkeletonPath,
            stem,
            [".ske.ps2", ".ske.ngc", ".ske"],
            ["SKE", "Skeletons"]);
        if (explicitPath != null
            && SkeletonAssetLoader.IsExplicitMeshSkeletonFileName(
                Path.GetFileName(explicitPath)))
        {
            try
            {
                return explicitPath.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
                    ? Ps2SkeletonFile.Parse(explicitPath)
                    : SkeletonFile.Parse(explicitPath);
            }
            catch
            {
                /* fall through to automatic discovery */
            }
        }

        var ps2Bytes = source.TryReadCompanion(stem + ".ske.ps2");
        if (ps2Bytes != null)
        {
            try
            {
                return Ps2SkeletonFile.Parse(ps2Bytes);
            }
            catch
            {
                /* fall through */
            }
        }

        // Cross-platform .ske and GC big-endian .ske.ngc both route through
        // SkeletonFile.Parse (which gates the THAW variant first).
        foreach (var extension in new[] { ".ske", ".ske.ngc" })
        {
            var skeBytes = source.TryReadCompanion(stem + extension);
            if (skeBytes == null)
            {
                continue;
            }

            try
            {
                return SkeletonFile.Parse(skeBytes);
            }
            catch
            {
                /* fall through */
            }
        }

        if (subFormat == Ps2SceneSubFormat.ThawSkin && source.FileSystemPath != null)
        {
            var skeletonPath = ThawSkeletonDiscovery.FindSkeletonPath(
                source.FileSystemPath, stem, true);
            if (skeletonPath != null)
            {
                try
                {
                    return skeletonPath.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
                        ? Ps2SkeletonFile.Parse(skeletonPath)
                        : SkeletonFile.Parse(skeletonPath);
                }
                catch
                {
                    /* proceed without skeleton */
                }
            }
        }

        if (subFormat == Ps2SceneSubFormat.ThawSkin && source is ArchiveAssetSource archiveSource)
        {
            var archiveResult = ThawSkeletonDiscovery.FindInArchive(
                archiveSource.Backend.Entries, archiveSource.Backend, stem, true);
            if (archiveResult is { } result)
            {
                try
                {
                    return result.EntryName.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
                        ? Ps2SkeletonFile.Parse(result.Bytes)
                        : SkeletonFile.Parse(result.Bytes);
                }
                catch
                {
                    /* proceed without skeleton */
                }
            }
        }

        return null;
    }

    internal static byte[]? ReadTextureCompanion(
        AssetSource source,
        string stem,
        string[] extensions,
        string[] subdirs,
        string? explicitPath = null,
        bool searchBuildTree = false,
        bool useNintendoArchiveParent = false)
    {
        if (source is MeshThumbnailIdentitySource observed)
        {
            observed.ValidateTextureSearch(explicitPath, searchBuildTree);
        }
        var path = ResolveExplicitPath(explicitPath, stem, extensions, subdirs);
        if (path != null)
        {
            return File.ReadAllBytes(path);
        }

        if (useNintendoArchiveParent)
        {
            if (source is ArchiveAssetSource archive && NintendoGeometryTextureParent.TrySelect(archive, out var texture))
            {
                return texture is null ? null : archive.Backend.ReadEntryBytes(texture);
            }
            if (source is MeshThumbnailIdentitySource identity && identity.TryReadNintendoGeometryTextureParent(out var parent))
            {
                return parent;
            }
        }

        var bytes = source.TryReadCompanion(stem, extensions, subdirs);
        if (bytes == null && source is ArchiveAssetSource archiveSource)
        {
            bytes = TryReadNearestPrecedingArchiveCompanion(archiveSource, extensions);
        }
        else if (bytes == null && source is MeshThumbnailIdentitySource thumbnailSource)
        {
            bytes = thumbnailSource.TryReadNearestPrecedingTexture(extensions);
        }

        if (bytes == null && searchBuildTree)
        {
            bytes = BuildTreeCompanionLocator.TryReadTextureCompanion(source, stem, extensions);
        }

        return bytes;
    }

    /// <summary>
    ///     THAW packages with stripped filenames store an anonymous texture entry
    ///     immediately before its anonymous MDL/SKIN entry (for example
    ///     000061B0.stex then 0000EEC0.mdl). Same-stem lookup cannot work for
    ///     those generated offset names, so fall back to the closest preceding
    ///     texture in the selected entry's package directory.
    /// </summary>
    /// <param name="source">Original archive entry whose directory and offset retain lookup precedence.</param>
    /// <param name="extensions">Eligible texture suffixes.</param>
    /// <returns>The exact selected array, or null when no original fallback is eligible.</returns>
    internal static byte[]? TryReadNearestPrecedingArchiveCompanion(
        ArchiveAssetSource source,
        IReadOnlyList<string> extensions)
    {
        if (source.Backend.Type != ArchiveAssetType.Pak || !HasOffsetGeneratedName(source.Entry.Name))
        {
            return null;
        }

        var entry = source.Backend.Entries
            .Where(candidate => candidate.Offset < source.Entry.Offset)
            .Where(candidate => string.Equals(
                candidate.Directory, source.Entry.Directory, StringComparison.OrdinalIgnoreCase))
            .Where(candidate => extensions.Any(extension =>
                candidate.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(static candidate => candidate.Offset)
            .FirstOrDefault();

        return entry == null ? null : source.Backend.ReadEntryBytes(entry);
    }

    private static bool HasOffsetGeneratedName(string entryName)
    {
        var stem = Path.GetFileNameWithoutExtension(entryName);
        return stem.Length == 8 && stem.All(static character =>
            character is >= '0' and <= '9'
                or >= 'A' and <= 'F'
                or >= 'a' and <= 'f');
    }

    internal static string? ResolveCompanionPath(
        AssetSource source,
        string stem,
        string extension,
        string? explicitPath)
    {
        var path = ResolveExplicitPath(explicitPath, stem, [extension], []);
        return path ?? source.TryResolveCompanionPath(stem + extension);
    }

    internal static string? ResolveExplicitPath(
        string? explicitPath,
        string stem,
        string[] extensions,
        string[] subdirs)
    {
        if (string.IsNullOrWhiteSpace(explicitPath))
        {
            return null;
        }

        if (File.Exists(explicitPath))
        {
            return explicitPath;
        }

        if (!Directory.Exists(explicitPath))
        {
            return null;
        }

        return CompanionSearch.FindCompanion(explicitPath, stem, extensions, subdirs);
    }

    /// <summary>
    ///     Archive view whose companion namespace is exactly the selected
    ///     entry's directory. General archive consumers retain
    ///     <see cref="ArchiveAssetSource" />'s unique remote-basename fallback;
    ///     inline collision identity must not use it.
    /// </summary>
    internal sealed class SameDirectoryArchiveAssetSource(ArchiveAssetSource source) : AssetSource
    {
        private readonly string _selectedDirectory = GetEntryDirectory(source.Entry);

        public override string DisplayName => source.DisplayName;
        public override string EntryName => source.EntryName;

        public override byte[] ReadBytes()
        {
            return source.ReadBytes();
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            return FindCompanionEntry(nameWithExtension) != null;
        }

        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            var entry = FindCompanionEntry(nameWithExtension);
            return entry == null ? null : source.Backend.ReadEntryBytes(entry);
        }

        public override byte[]? TryReadCompanion(
            string stem,
            IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            foreach (var extension in extensions)
            {
                var bytes = TryReadCompanion(stem + extension);
                if (bytes != null)
                {
                    return bytes;
                }
            }

            return null;
        }

        private ArchiveEntry? FindCompanionEntry(string nameWithExtension)
        {
            ArchiveEntry? match = null;
            foreach (var candidate in source.Backend.FindAllByName(nameWithExtension))
            {
                if (!string.Equals(
                        GetEntryDirectory(candidate),
                        _selectedDirectory,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Duplicate basenames in one directory have no authoritative
                // owner; mirror ArchiveAssetSource's fail-closed behavior.
                if (match != null)
                {
                    return null;
                }

                match = candidate;
            }

            return match;
        }

        private static string GetEntryDirectory(ArchiveEntry entry)
        {
            if (!string.IsNullOrEmpty(entry.Directory))
            {
                return entry.Directory.Replace('\\', '/').Trim('/');
            }

            var normalized = entry.Name.Replace('\\', '/');
            var separator = normalized.LastIndexOf('/');
            return separator < 0 ? string.Empty : normalized[..separator].Trim('/');
        }
    }

    private readonly record struct OwnedPsxCompanion(string Name, byte[] Bytes);

    private enum V20EnvironmentMatch
    {
        NotFamily,
        Registered,
        Unregistered
    }

    /// <summary>
    ///     A PSX level file's companion naming: the trigger/items lookup stem, the
    ///     model-bank filename, and whether the sibling TRG's PLATFORM/MANIPOB
    ///     model overlay should be applied. Enabled for every supported game — all
    ///     place their TRG nodes at div 2.25 (Spider-Man and THPS PLATFORM nodes
    ///     are coincident with the bank; Apocalypse nodes are re-instances that
    ///     stay in-bounds, verified against its pickup constructor's node scale).
    ///     The per-game flag is retained as the knob to gate a build whose overlay
    ///     placement later proves unfaithful.
    /// </summary>
    internal readonly record struct PsxLevelCompanions(
        string LevelStem,
        string BankCompanionName,
        bool ApplyTriggerOverlay);

    internal readonly record struct PsxAlternateAuthoredSkyBank(
        TrgFile Trigger,
        string BankCompanionName,
        byte[] BankBytes);
}
