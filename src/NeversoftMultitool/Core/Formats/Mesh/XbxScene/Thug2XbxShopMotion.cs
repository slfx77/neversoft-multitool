// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Resolves the registered human rig and the repeating tail of the THUG2 shop animation script.</summary>
internal sealed record Thug2XbxShopMotion(string RigPath, string ClipPath, string ClipName)
{
    internal static Thug2XbxShopMotion Read(Thug2XbxSkaterCatalog catalog, CancellationToken token)
    {
        return catalog.ReadScripts(read => Read(read, token), token)
            ?? throw new InvalidDataException("The selected THUG2 script owner cannot supply the shop animation.");
    }

    internal static Thug2XbxShopMotion Read(Func<string, byte[]?> read, CancellationToken token)
    {
        var (_, skeleton) = ReadScript(read, "scripts/game/skeleton.qb", token);
        var (shopSource, shop) = ReadScript(read, "scripts/game/menu/skateshop.qb", token);
        var (_, animations) = ReadScript(read, "scripts/allanims.qb", token);
        var rig = skeleton.RequireGlobal("skater_asset_info").Require("skater_skeleton");
        var rigPath = FindRig(skeleton, rig.Key);
        var loop = FindLoop(shop);
        if (!shopSource.LocalNames.TryGetValue(loop, out var clipName) || QbChecksum.HashLower(clipName) != loop)
        {
            throw shop.Bad("The repeating shop idle has no original name.");
        }
        // The human base animation set is loaded by animload_<skeleton>_0.
        var clipPath = FindClip(animations, rig.Name, rig.Key, loop);
        return new Thug2XbxShopMotion(rigPath, clipPath, clipName);
    }

    private static (QbFile, Thps3ProQb) ReadScript(Func<string, byte[]?> read, string path, CancellationToken token)
    {
        var bytes = read(path) ?? throw new InvalidDataException($"Missing THUG2 shop script '{path}'.");
        var file = Thug2XbxSkaterRoster.Parse(bytes, path, token);
        return (file, new Thps3ProQb(file, token));
    }

    private static ReadOnlySpan<QbToken> Function(Thps3ProQb script, string name) =>
        (script.Function(QbChecksum.HashLower(name)) ?? throw script.Bad($"Missing '{name}' function.")).Span;

    private static string FindRig(Thps3ProQb script, uint rig)
    {
        var code = Function(script, "skeletonload_all");
        string? path = null;
        for (var i = 0; i + 4 < code.Length; i++)
        {
            if (Thps3ProQb.Named(code[i], "LoadSkeleton") && Thps3ProQb.Assigns(code, i + 1, "name", QbTokenType.String)
                && code[i + 4].Type == QbTokenType.Name && code[i + 4].NameChecksum == rig)
            {
                path = path is null ? code[i + 3].StringValue : throw script.Bad("The skater rig has two registrations.");
            }
        }
        return path ?? throw script.Bad("The skater rig has no registered skeleton path.");
    }

    private static uint FindLoop(Thps3ProQb script)
    {
        var code = Function(script, "SkateshopAI");
        // Earlier PlayAnim calls can be random entrance animations. The final loop repeats this one action.
        if (code.Length >= 10)
        {
            var tail = code[^10..];
            if (tail[0].Type == QbTokenType.KeywordBegin && Thps3ProQb.Named(tail[1], "wait")
                && tail[2].Type == QbTokenType.Integer && tail[2].IntValue == 1 && Thps3ProQb.Named(tail[3], "frame")
                && Thps3ProQb.Named(tail[4], "PlayAnim") && Thps3ProQb.Assigns(tail, 5, "Anim", QbTokenType.Name)
                && Thps3ProQb.Named(tail[8], "Obj_WaitAnimFinished") && tail[9].Type == QbTokenType.KeywordRepeat)
            {
                return tail[7].NameChecksum;
            }
        }
        throw script.Bad("No supported repeating shop idle was declared.");
    }

    private static string FindClip(Thps3ProQb script, string rigName, uint rigKey, uint clipKey)
    {
        var code = Function(script, "animload_" + rigName + "_0");
        uint? reference = null;
        string? path = null;
        for (var i = 0; i + 1 < code.Length; i++)
        {
            if (Thps3ProQb.Named(code[i], "SetReferenceChecksum"))
            {
                reference = code[i + 1].Type == QbTokenType.Name ? code[i + 1].NameChecksum : null;
            }
            if (reference != rigKey || i + 8 >= code.Length || code[i].Type != QbTokenType.Arg
                || !Thps3ProQb.Named(code[i + 1], "LoadFunction") || code[i + 2].Type != QbTokenType.KeywordAllArgs
                || !Thps3ProQb.Assigns(code, i + 3, "name", QbTokenType.String)
                || !Thps3ProQb.Assigns(code, i + 6, "descChecksum", QbTokenType.Name) || code[i + 8].NameChecksum != clipKey)
            {
                continue;
            }
            path = path is null ? code[i + 5].StringValue : throw script.Bad("The selected skater idle has two registrations.");
        }
        return path ?? throw script.Bad("The repeating shop idle is not registered for the skater rig.");
    }
}
