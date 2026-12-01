// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using Value = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>One source-owned body for the Project 8 PSP portrait.</summary>
internal sealed record PspProject8SkaterSelection(string Owner, string BodyPath)
{
    private const string HawkBody = "models/skater_pro/shaba_tonyhawk.skin.psp";
    private const uint CasScriptAsset = 0xED0B99F4;
    private const uint HawkAppearance = 0x8BA13468;
    private const uint HawkBodyOption = 0x92AADAB8;
    private static readonly uint[] AppearanceSlots = [
        Key.HashLower("CAS_BODY"), Key.HashLower("board"), Key.HashLower("griptape"), Key.HashLower("deck_graphic")];
    private static readonly uint[] BodyFields = [
        Key.HashLower("desc_id"), Key.HashLower("frontend_desc"), Key.HashLower("mesh"), Key.HashLower("hidden")];

    /// <summary>Checks the literal Hawk body selection again against the same original owner.</summary>
    internal static PspProject8SkaterSelection? TryRead(PspRemixParkSources sources, string owner,
        string actorId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!actorId.Equals("hawk", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        try
        {
            var profile = ReadScript(sources, owner, "pak/qb.pak.psp", "scripts/game/skater/skater_profile.qb.psp",
                ".qb", token);
            if (profile is null || FindRow(profile, "master_skater_list", "name", Key.HashLower("hawk"), token) is not { } hawk ||
                !hawk.Flag("is_pro") || hawk.Flag("not_in_frontend") ||
                hawk.Require("default_appearance").Key != HawkAppearance ||
                hawk.Require("stance").Key != Key.HashLower("goofy"))
            {
                return null;
            }

            // The original SQB records a compact asset key alongside its resolved script path.
            var appearances = ReadScript(sources, owner, "pak/cas/cas.pak.psp", "pak/cas/cas_scripts.qb.psp",
                ".sqb", token, CasScriptAsset);
            if (appearances is null || appearances.Global(HawkAppearance) is not { } outfit ||
                !SupportsFields(outfit, AppearanceSlots, token))
            {
                return null;
            }

            // Board, grip and deck slots are independent of the portrait's body selection.
            var selection = outfit.Require("CAS_BODY");
            if (!SupportsFields(selection, [Key.HashLower("desc_id")], token) ||
                selection.Require("desc_id").Key != HawkBodyOption ||
                FindRow(appearances, "CAS_BODY", "desc_id", HawkBodyOption, token) is not { } body ||
                !SupportsFields(body, BodyFields, token))
            {
                return null;
            }
            var path = AssetSource.NormalizeRelativeCompanionPath(body.Require("mesh").Text);
            if (path is null || !(path + ".psp").Equals(HawkBody, StringComparison.OrdinalIgnoreCase) ||
                sources.FindFile(HawkBody) is not { } bodySource || !MatchesOwner(bodySource, owner, HawkBody))
            {
                return null;
            }
            return new PspProject8SkaterSelection(owner, HawkBody);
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
