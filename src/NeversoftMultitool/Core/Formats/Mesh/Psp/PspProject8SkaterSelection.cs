// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using Value = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>One source-owned body for the Project 8 PSP portrait.</summary>
internal sealed record PspProject8SkaterSelection(string Owner, string BodyPath, uint ActorKey,
    float ObjectScale)
{
    private const uint CasScriptAsset = 0xED0B99F4;
    private static readonly Dictionary<uint, StockPortrait> StockPortraits = new()
    {
        [Key.HashLower("hawk")] = new("models/skater_pro/shaba_tonyhawk.skin.psp", 0x8BA13468, 0x92AADAB8, "goofy"),
        [Key.HashLower("adams")] = new("models/skater_pro/shaba_adams.skin.psp", 0xFED182DF, 0x781B5BE5, "regular"),
        [Key.HashLower("burnquist")] = new("models/skater_pro/shaba_burnquist.skin.psp", 0x35C3D898, 0x1DC3D733, "regular"),
        [Key.HashLower("dollin")] = new("models/skater_pro/shaba_dollin.skin.psp", 0xD800BA0B, 0x1E8AA960, "goofy"),
        [Key.HashLower("huston")] = new("models/skater_pro/shaba_nyjah.skin.psp", 0xC987E7D4, 0x72BD2A77, "goofy"),
        [Key.HashLower("margera")] = new("models/skater_pro/shaba_bam.skin.psp", 0xE591A684, 0x88A15F0B, "goofy"),
        [Key.HashLower("mullen")] = new("models/skater_pro/shaba_mullen.skin.psp", 0x79EA2BEC, 0xBF603887, "regular"),
        [Key.HashLower("rodriguez")] = new("models/skater_pro/shaba_rodriguez.skin.psp", 0x40FE5D8D, 0x68FE5226, "goofy"),
        [Key.HashLower("sheckler")] = new("models/skater_pro/shaba_sheckler.skin.psp", 0xD1CA08EB, 0xD37D3DD3, "regular"),
        [Key.HashLower("song")] = new("models/skater_pro/shaba_song.skin.psp", 0x94912CCF, 0x8D9AC21F, "goofy"),
        [Key.HashLower("williams")] = new("models/skater_pro/shaba_williams.skin.psp", 0x4BA72AFA, 0x49101FC2, "goofy"),
        [0xAD3C2F60u] = new("models/skater_pro/shaba_mikev.skin.psp", 0x4FB467DB, 0x95125518, "regular"),
        [0x7366ABA6u] = new("models/skater_pro/shaba_hosoi.skin.psp", 0xF4368B49, 0x72FC5273, "regular"),
        [0xF5BD5EB3u] = new("models/skater_pro/sec_Pro_Staab.skin.psp", 0x72ED7E5C, 0xF427A766, "regular"),
        [0xF41EE5CEu] = new("models/skater_pro/sec_zombie.skin.psp", 0xC42C4A07, 0x02A6596C, "goofy"),
        [0x8C666DD4u] = new("models/skater_pro/sec_barker.skin.psp", 0xBC54C21D, 0x7ADED176, "regular"),
        [0x64211E9Cu] = new("models/peds/goal_peds/gped_jasonlee/gped_jasonlee.skin.psp", 0x8F509EA1, 0xE8883F37, "goofy")
    };
    private static readonly uint DoNotPreload = Key.HashLower("do_not_preload");
    private static readonly uint[] AppearanceSlots = [
        Key.HashLower("CAS_BODY"), Key.HashLower("board"), Key.HashLower("griptape"), Key.HashLower("deck_graphic"),
        Key.HashLower("scale")];
    private static readonly uint[] BodyFields = [
        Key.HashLower("desc_id"), Key.HashLower("frontend_desc"), Key.HashLower("mesh"), Key.HashLower("hidden"), DoNotPreload];

    private sealed record StockPortrait(string BodyPath, uint Appearance, uint BodyOption, string Stance);

    /// <summary>Checks a literal stock body selection against the same original owner.</summary>
    internal static PspProject8SkaterSelection? TryRead(PspRemixParkSources sources, string owner,
        uint actorKey, CancellationToken token) => Reader(sources, owner, token)(actorKey);

    /// <summary>Shares detached profile and CAS declarations only within one roster read.</summary>
    internal static Func<uint, PspProject8SkaterSelection?> Reader(PspRemixParkSources sources, string owner,
        CancellationToken token)
    {
        Thps3ProQb? profile = null;
        Thps3ProQb? appearances = null;
        var profileRead = false;
        var appearancesRead = false;
        return Read;

        PspProject8SkaterSelection? Read(uint actorKey)
        {
            token.ThrowIfCancellationRequested();
            if (!StockPortraits.TryGetValue(actorKey, out var portrait))
            {
                return null;
            }
            try
            {
                if (!profileRead)
                {
                    profile = ReadScript(sources, owner, "pak/qb.pak.psp", "scripts/game/skater/skater_profile.qb.psp",
                        ".qb", token);
                    profileRead = true;
                }
                if (profile is null || FindRow(profile, "master_skater_list", "name", actorKey, token) is not { } row ||
                    !row.Flag("is_pro") || row.Flag("not_in_frontend") ||
                    row.Require("default_appearance").Key != portrait.Appearance ||
                    row.Require("stance").Key != Key.HashLower(portrait.Stance))
                {
                    return null;
                }

                // The original SQB records a compact asset key alongside its resolved script path.
                if (!appearancesRead)
                {
                    appearances = ReadScript(sources, owner, "pak/cas/cas.pak.psp", "pak/cas/cas_scripts.qb.psp",
                        ".sqb", token, CasScriptAsset);
                    appearancesRead = true;
                }
                if (appearances is null || appearances.Global(portrait.Appearance) is not { } outfit ||
                    !SupportsFields(outfit, AppearanceSlots, token) || ReadObjectScale(outfit) is not { } scale)
                {
                    return null;
                }

                // Board, grip and deck slots are independent of the portrait's body selection.
                var selection = outfit.Require("CAS_BODY");
                if (!SupportsFields(selection, [Key.HashLower("desc_id")], token) ||
                    selection.Require("desc_id").Key != portrait.BodyOption ||
                    FindRow(appearances, "CAS_BODY", "desc_id", portrait.BodyOption, token) is not { } body ||
                    !SupportsFields(body, BodyFields, token) ||
                    body.Fields().Any(field => field.Key.Key == DoNotPreload && field.Data.HasValue))
                {
                    return null;
                }
                var path = AssetSource.NormalizeRelativeCompanionPath(body.Require("mesh").Text);
                if (path is null || !(path + ".psp").Equals(portrait.BodyPath, StringComparison.OrdinalIgnoreCase) ||
                    sources.FindFile(portrait.BodyPath) is not { } bodySource || !MatchesOwner(bodySource, owner, portrait.BodyPath))
                {
                    return null;
                }
                return new PspProject8SkaterSelection(owner, portrait.BodyPath, actorKey, scale);
            }
            catch (Exception failure) when (PspRemixParkSources.OptionalFailure(failure))
            {
                return null;
            }
        }
    }

    private static float? ReadObjectScale(Value outfit)
    {
        if (outfit.Field("scale") is not { } value)
        {
            return 1f;
        }

        // The retail appearance builder accepts a scalar or a three-component model scale.
        float scale;
        if (value.Kind == QbTokenType.Vector)
        {
            var vector = value.Vector;
            if (vector.X != vector.Y || vector.X != vector.Z)
            {
                return null;
            }
            scale = vector.X;
        }
        else if (value.Kind is QbTokenType.Integer or QbTokenType.Float)
        {
            scale = value.Number;
        }
        else
        {
            return null;
        }

        return float.IsFinite(scale) && scale > 0 ? scale : null;
    }

    private static Thps3ProQb? ReadScript(PspRemixParkSources sources, string owner, string packagePath,
        string memberPath, string type, CancellationToken token, uint? assetKey = null)
    {
        if (sources.FindFile(packagePath) is not { } source || !MatchesOwner(source, owner, packagePath))
        {
            return null;
        }
        var script = PspProject8ParkPackage.ReadPackage(source,
            package => PspProject8ParkPackage.ReadMember(package, memberPath, token, type, assetKey), token);
        return script is null ? null : new Thps3ProQb(script, token);
    }

    private static bool MatchesOwner(AssetSource source, string owner, string relativePath)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return source switch
        {
            ArchiveAssetSource member => PspRemixParkSources.IsDisc(member.Backend) &&
                Path.GetFullPath(member.Backend.ArchivePath).Equals(Path.GetFullPath(owner), comparison),
            FileSystemAssetSource file => PspRemixParkPaths.DataForMember(file.FileSystemPath, relativePath) is { } root &&
                root.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(owner)), comparison),
            _ => false
        };
    }

    private static Value? FindRow(Thps3ProQb source, string table, string field, uint id, CancellationToken token)
    {
        Value? match = null;
        foreach (var row in source.RequireGlobal(table).Elements())
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind != QbTokenType.StartStruct ||
                row.Field(field) is not { Kind: QbTokenType.Name } identity || identity.Key != id)
            {
                continue;
            }
            if (match.HasValue)
            {
                throw source.Bad($"Ambiguous Project 8 '{table}' entry.");
            }
            match = row;
        }
        return match;
    }

    private static bool SupportsFields(Value value, ReadOnlySpan<uint> allowed, CancellationToken token)
    {
        var seen = new HashSet<uint>();
        foreach (var field in value.Fields())
        {
            token.ThrowIfCancellationRequested();
            if (!allowed.Contains(field.Key.Key) || !seen.Add(field.Key.Key))
            {
                return false;
            }
        }
        return !value.InlineScripts().Any();
    }
}
