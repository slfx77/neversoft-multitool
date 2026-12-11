// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Reads the retail skater-selection idles and their original Project 8 PSP human rig.</summary>
internal static class PspProject8SkaterMotion
{
    internal const string IdleName = "Pro_Idle04a";
    internal const string AlternateIdleName = "Pro_Idle04b";
    private const string BehaviorName = "SkateshopBehavior1";

    internal static string? FindSelectorAction(string name)
    {
        if (name.Equals(IdleName, StringComparison.OrdinalIgnoreCase)) return IdleName;
        return name.Equals(AlternateIdleName, StringComparison.OrdinalIgnoreCase) ? AlternateIdleName : null;
    }

    internal static (Ps2Skeleton Rig, SkaAnimation Idle, SkaAnimation Alternate) Read(
        PspRemixParkSources sources, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sources.FindFile("pak/qb.pak.psp") is null ||
            PspProject8ParkPackage.ReadScripts(sources, token,
                "scripts/game/skeleton.qb.psp", "scripts/game/menu/skateshop.qb.psp") is not { } scripts ||
            new Thps3ProQb(scripts.Manifest, token).RequireGlobal("skater_asset_info").Require("skater_skeleton").Key != PspProject8MenuAnimationCatalog.RigKey ||
            !DeclaresSelectionIdles(new Thps3ProQb(scripts.Menu, token)))
        {
            throw new InvalidDataException("The Project 8 PSP skater selector does not declare the original rig and idles.");
        }

        var rig = PspProject8MenuAnimationCatalog.ReadHumanRig(sources, token);
        var registry = PspProject8MenuAnimationCatalog.ReadRegistry(sources, token)
            ?? throw new InvalidDataException("Missing Project 8 PSP menu animation registry.");
        var registrations = new Dictionary<uint, PspProject8MenuAnimationCatalog.Registration>();
        PspProject8MenuAnimationCatalog.ReadLoader(registry, PspProject8MenuAnimationCatalog.FrontEnd, registrations, token);
        if (!RegistersIdle(registrations, IdleName) || !RegistersIdle(registrations, AlternateIdleName))
        {
            throw new InvalidDataException("The Project 8 PSP frontend animation registry does not bind both selector idles to their rig.");
        }

        var table = PspProject8MenuAnimationCatalog.ReadKeyTables(sources, token);
        var actions = PspProject8MenuAnimationCatalog.ReadRequiredPackage(sources, PspProject8MenuAnimationCatalog.MenuPackage, package =>
        {
            var startup = PspProject8ParkPackage.ReadMember(package, PspProject8MenuAnimationCatalog.MenuScript, token,
                ".sqb", 0x874A0134);
            if (startup is null || !PspProject8MenuAnimationCatalog.References(new Thps3ProQb(startup, token),
                    "z_mainmenu_startup", PspProject8MenuAnimationCatalog.FrontEnd))
            {
                return null;
            }
            return new[]
            {
                ReadIdle(package, IdleName, 3016, table, token),
                ReadIdle(package, AlternateIdleName, 10836, table, token)
            };
        }, token);
        token.ThrowIfCancellationRequested();
        return (rig, actions[0], actions[1]);
    }

    private static SkaAnimation ReadIdle(IArchiveFileSystem package, string name, int length,
        SkaCompressTable table, CancellationToken token)
    {
        // The package indexes animations by the descriptor checksum plus the reference skeleton checksum.
        var key = unchecked(Key.HashLower(name) + PspProject8MenuAnimationCatalog.RigKey);
        var bytes = PspProject8MenuAnimationCatalog.ReadAsset(package, ".ska", key, length, token);
        return PspProject8MenuAnimationCatalog.ParseClip(bytes, name, table);
    }

    private static bool DeclaresSelectionIdles(Thps3ProQb shop)
    {
        if (!PspProject8MenuAnimationCatalog.References(shop, "create_select_skater_menu", "ss_setup_skater") ||
            !PspProject8MenuAnimationCatalog.References(shop, "ss_setup_skater", "SkateshopAI") ||
            !PspProject8MenuAnimationCatalog.References(shop, "SkateshopAI", BehaviorName) ||
            shop.Function(Key.HashLower(BehaviorName)) is not { } behavior)
        {
            return false;
        }

        // Both retail branches start this clip. One later plays the alternate Pro_Idle04b.
        var tokens = behavior.Span;
        var first = true;
        for (var i = 0; i + 5 < tokens.Length; i++)
        {
            if (!Thps3ProQb.Named(tokens[i], "Skater_PlayAnim"))
            {
                continue;
            }
            var name = first ? IdleName : AlternateIdleName;
            if (tokens[i + 1].Type == QbTokenType.StartStruct &&
                Thps3ProQb.Assigns(tokens, i + 2, "anim", QbTokenType.Name) &&
                Thps3ProQb.Named(tokens[i + 4], name) && tokens[i + 5].Type == QbTokenType.EndStruct)
            {
                if (!first) return true;
                first = false;
            }
            else if (first)
            {
                return false;
            }
        }
        return false;
    }

    private static bool RegistersIdle(
        IReadOnlyDictionary<uint, PspProject8MenuAnimationCatalog.Registration> registrations, string name)
    {
        var descriptor = Key.HashLower(name);
        var path = $@"anims\THPS7_SkaterSelect\{name}.ska";
        return registrations.TryGetValue(unchecked(PspProject8MenuAnimationCatalog.RigKey + descriptor), out var registration) &&
            string.Equals(registration.Path, path, StringComparison.OrdinalIgnoreCase);
    }
}
