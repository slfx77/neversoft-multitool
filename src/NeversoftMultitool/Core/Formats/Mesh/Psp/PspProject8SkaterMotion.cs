// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Reads the initial retail skater-selection idle and its original Project 8 PSP human rig.</summary>
internal static class PspProject8SkaterMotion
{
    internal const string IdleName = "Pro_Idle04a";
    private const string RigName = "THPS7_human";
    private const string LoaderName = "animload_THPS7_FrontEnd";
    private const string BehaviorName = "SkateshopBehavior1";
    private const string MenuPackage = "worlds/worldzones/z_mainmenu/z_mainmenu.pak.psp";
    private const string MenuScript = "worlds/worldzones/z_mainmenu/z_mainmenu_scripts.qb.psp";
    private const string LoaderPackage = "pak/dbgq.pak.psp";
    private const string LoaderScript = "scripts/allanims.qb.psp";
    private const string IdlePath = @"anims\THPS7_SkaterSelect\Pro_Idle04a.ska";
    private const int BoneCount = 52;
    private const uint IdleFlags = 0x06834000;
    private static readonly uint RigKey = Key.HashLower(RigName);
    private static readonly uint IdleKey = Key.HashLower(IdleName);

    internal static (Ps2Skeleton Rig, SkaAnimation Idle) Read(PspRemixParkSources sources, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sources.FindFile("pak/qb.pak.psp") is null ||
            PspProject8ParkPackage.ReadScripts(sources, token,
                "scripts/game/skeleton.qb.psp", "scripts/game/menu/skateshop.qb.psp") is not { } scripts ||
            new Thps3ProQb(scripts.Manifest, token).RequireGlobal("skater_asset_info").Require("skater_skeleton").Key != RigKey ||
            !DeclaresSelectionIdle(new Thps3ProQb(scripts.Menu, token)))
        {
            throw new InvalidDataException("The Project 8 PSP skater selector does not declare the original rig and idle.");
        }

        var rigBytes = ReadPackage(sources, "worlds/global/global.pak.psp", package =>
            ReadAsset(package, ".ske", RigKey, 5376, token), token);
        if (!ThawSkeletonFile.IsExactLittleEndianThawSkeleton(rigBytes))
        {
            throw new InvalidDataException("Invalid Project 8 PSP THPS7_human skeleton.");
        }

        var rig = ThawSkeletonFile.Parse(rigBytes);
        if (rig.Bones.Length != BoneCount || rig.Bones[30].NameChecksum != Key.HashLower("Bone_Head"))
        {
            throw new InvalidDataException("The Project 8 PSP THPS7_human skeleton has an unexpected joint order.");
        }

        var loader = ReadPackage(sources, LoaderPackage, package =>
            PspProject8ParkPackage.ReadMember(package, LoaderScript, token), token);
        if (!RegistersIdle(new Thps3ProQb(loader, token)))
        {
            throw new InvalidDataException("The Project 8 PSP frontend animation registries do not bind the selector idle to its rig.");
        }

        // The package indexes animations by the descriptor checksum plus the reference skeleton checksum.
        var clipKey = unchecked(IdleKey + RigKey);
        var clipBytes = ReadPackage(sources, MenuPackage, package =>
        {
            var startup = PspProject8ParkPackage.ReadMember(package, MenuScript, token, ".sqb", 0x874A0134);
            return startup != null && References(new Thps3ProQb(startup, token), "z_mainmenu_startup", LoaderName)
                ? ReadAsset(package, ".ska", clipKey, 3016, token)
                : null;
        }, token);
        if (BinaryPrimitives.ReadUInt32LittleEndian(clipBytes) != SkaThawParser.ThawVersion ||
            BinaryPrimitives.ReadUInt32LittleEndian(clipBytes.AsSpan(4)) != IdleFlags)
        {
            throw new InvalidDataException($"Invalid Project 8 PSP {IdleName} animation header.");
        }

        var table = SkaCompressTable.TryLoad(
            ReadFile(sources, "anims/standardkeyq.bin", token), ReadFile(sources, "anims/standardkeyt.bin", token))
            ?? throw new InvalidDataException("Invalid Project 8 PSP animation key tables.");
        var idle = SkaFile.Parse(clipBytes, table);
        if (idle.BoneTracks.Length != rig.Bones.Length || !float.IsFinite(idle.Duration) || idle.Duration <= 0 ||
            idle.CustomKeys.Length != 0)
        {
            throw new InvalidDataException("The Project 8 PSP selection idle does not match its source rig.");
        }

        token.ThrowIfCancellationRequested();
        return (rig, idle);
    }

    private static bool DeclaresSelectionIdle(Thps3ProQb shop)
    {
        if (!References(shop, "create_select_skater_menu", "ss_setup_skater") ||
            !References(shop, "ss_setup_skater", "SkateshopAI") ||
            !References(shop, "SkateshopAI", BehaviorName) ||
            shop.Function(Key.HashLower(BehaviorName)) is not { } behavior)
        {
            return false;
        }

        // Both retail branches start this clip. One later plays the alternate Pro_Idle04b.
        var tokens = behavior.Span;
        for (var i = 0; i + 5 < tokens.Length; i++)
        {
            if (Thps3ProQb.Named(tokens[i], "Skater_PlayAnim"))
            {
                return tokens[i + 1].Type == QbTokenType.StartStruct &&
                    Thps3ProQb.Assigns(tokens, i + 2, "anim", QbTokenType.Name) &&
                    Thps3ProQb.Named(tokens[i + 4], IdleName) && tokens[i + 5].Type == QbTokenType.EndStruct;
            }
        }
        return false;
    }

    private static bool RegistersIdle(Thps3ProQb script)
    {
        if (script.Function(Key.HashLower(LoaderName)) is not { } loader)
        {
            return false;
        }

        var tokens = loader.Span;
        var usesHumanRig = false;
        for (var i = 0; i + 1 < tokens.Length; i++)
        {
            if (Thps3ProQb.Named(tokens[i], "SetReferenceChecksum"))
            {
                usesHumanRig = Thps3ProQb.Named(tokens[i + 1], RigName);
            }
            if (usesHumanRig && i + 8 < tokens.Length && tokens[i].Type == QbTokenType.Arg &&
                Thps3ProQb.Named(tokens[i + 1], "LoadFunction") && tokens[i + 2].Type == QbTokenType.KeywordAllArgs &&
                Thps3ProQb.Assigns(tokens, i + 3, "name", QbTokenType.String) &&
                string.Equals(tokens[i + 5].StringValue, IdlePath, StringComparison.OrdinalIgnoreCase) &&
                Thps3ProQb.Assigns(tokens, i + 6, "descChecksum", QbTokenType.Name) &&
                Thps3ProQb.Named(tokens[i + 8], IdleName))
            {
                return true;
            }
        }
        return false;
    }

    private static bool References(Thps3ProQb script, string function, string name)
    {
        if (script.Function(Key.HashLower(function)) is not { } body)
        {
            return false;
        }

        foreach (var token in body.Span)
        {
            if (Thps3ProQb.Named(token, name))
            {
                return true;
            }
        }
        return false;
    }

    private static T ReadPackage<T>(PspRemixParkSources sources, string path, Func<IArchiveFileSystem, T?> read,
        CancellationToken token) where T : class
    {
        var source = sources.FindFile(path) ?? throw new InvalidDataException($"Missing Project 8 PSP package '{path}'.");
        return PspProject8ParkPackage.ReadPackage(source, read, token) ??
            throw new InvalidDataException($"Missing Project 8 PSP skater motion data in '{path}'.");
    }

    private static byte[]? ReadAsset(IArchiveFileSystem package, string type, uint assetKey, int length, CancellationToken token)
    {
        var typeKey = Key.HashLower(type);
        var matches = package.Entries.Where(entry => entry.PakAssetChecksum == assetKey).Take(2).ToArray();
        if (matches is not [{ PakFlags: 0, InCompanion: false } member] ||
            member.PakTypeHash != typeKey || member.Size != length)
        {
            return null;
        }

        using var stream = package.OpenRead(member, token);
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static byte[] ReadFile(PspRemixParkSources sources, string path, CancellationToken token) =>
        PspRemixParkSources.ReadSmall(sources.FindFile(path) ??
            throw new InvalidDataException($"Missing Project 8 PSP animation input '{path}'."), token);
}
