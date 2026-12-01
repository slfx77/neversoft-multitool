// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using Value = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>One source-owned body for the Project 8 PSP portrait.</summary>
internal sealed record PspProject8SkaterSelection(string Owner, string BodyPath, string ModelName, string ModelProfile)
{
    private const uint CasScriptAsset = 0xED0B99F4;
    private static readonly Dictionary<string, StockPortrait> StockPortraits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["hawk"] = new("Pro_Hawk", "mv_Shaba_Pro_Hawk",
            "models/skater_pro/shaba_tonyhawk.skin.psp", 0x8BA13468, 0x92AADAB8),
        ["dollin"] = new("Pro_Dollin", "mv_Shaba_Pro_Dollin",
            "models/skater_pro/shaba_dollin.skin.psp", 0xD800BA0B, 0x1E8AA960),
        ["margera"] = new("Pro_Margera", "mv_Shaba_Pro_Bam",
            "models/skater_pro/shaba_bam.skin.psp", 0xE591A684, 0x88A15F0B)
    };
    private static readonly uint DoNotPreload = Key.HashLower("do_not_preload");
    private static readonly uint[] AppearanceSlots = [
        Key.HashLower("CAS_BODY"), Key.HashLower("board"), Key.HashLower("griptape"), Key.HashLower("deck_graphic")];
    private static readonly uint[] BodyFields = [
        Key.HashLower("desc_id"), Key.HashLower("frontend_desc"), Key.HashLower("mesh"), Key.HashLower("hidden"), DoNotPreload];

    private sealed record StockPortrait(string ModelName, string ModelProfile, string BodyPath, uint Appearance, uint BodyOption);

    /// <summary>Checks a literal stock body selection against the same original owner.</summary>
    internal static PspProject8SkaterSelection? TryRead(PspRemixParkSources sources, string owner,
        string actorId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!StockPortraits.TryGetValue(actorId, out var portrait))
        {
            return null;
        }
        try
        {
            var profile = ReadScript(sources, owner, "pak/qb.pak.psp", "scripts/game/skater/skater_profile.qb.psp",
                ".qb", token);
            if (profile is null || FindRow(profile, "master_skater_list", "name", Key.HashLower(actorId), token) is not { } row ||
                !row.Flag("is_pro") || row.Flag("not_in_frontend") ||
                row.Require("default_appearance").Key != portrait.Appearance ||
                row.Require("stance").Key != Key.HashLower("goofy"))
            {
                return null;
            }

            // The original SQB records a compact asset key alongside its resolved script path.
            var appearances = ReadScript(sources, owner, "pak/cas/cas.pak.psp", "pak/cas/cas_scripts.qb.psp",
                ".sqb", token, CasScriptAsset);
            if (appearances is null || appearances.Global(portrait.Appearance) is not { } outfit ||
                !SupportsFields(outfit, AppearanceSlots, token))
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
            return new PspProject8SkaterSelection(owner, portrait.BodyPath, portrait.ModelName, portrait.ModelProfile);
        }
        catch (Exception failure) when (PspRemixParkSources.OptionalFailure(failure))
        {
            return null;
        }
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
