// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Reads the authored model-select idle and its original Project 8 PSP human rig.</summary>
internal static class PspProject8SkaterMotion
{
    internal const string IdleName = "Ped_M_Idle1";

    private const string RigName = "THPS7_human";
    private const int BoneCount = 52;
    private const uint IdleFlags = 0x06834000;
    private static readonly uint RigKey = Key.HashLower(RigName);
    private static readonly uint IdleKey = Key.HashLower(IdleName);

    internal static (Ps2Skeleton Rig, SkaAnimation Idle) Read(PspRemixParkSources sources, PspProject8SkaterSelection selection,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sources.FindFile("pak/qb.pak.psp") is null ||
            PspProject8ParkPackage.ReadScripts(sources, token,
                "scripts/game/skeleton.qb.psp", "scripts/game/menu/models.qb.psp") is not { } scripts ||
            new Thps3ProQb(scripts.Manifest, token).RequireGlobal("skater_asset_info").Require("skater_skeleton").Key != RigKey ||
            !HasModelIdle(scripts.Menu, selection.ModelName, Key.HashLower(selection.ModelProfile), token))
        {
            throw new InvalidDataException($"The Project 8 PSP scripts do not declare the human rig and model-select idle for '{selection.ModelName}'.");
        }

        var rigBytes = ReadMember(sources, "worlds/global/global.pak.psp", ".ske", RigKey, 5376, token);
        if (!ThawSkeletonFile.IsExactLittleEndianThawSkeleton(rigBytes))
        {
            throw new InvalidDataException("Invalid Project 8 PSP THPS7_human skeleton.");
        }

        var rig = ThawSkeletonFile.Parse(rigBytes);
        if (rig.Bones.Length != BoneCount || rig.Bones[30].NameChecksum != Key.HashLower("Bone_Head"))
        {
            throw new InvalidDataException("The Project 8 PSP THPS7_human skeleton has an unexpected joint order.");
        }

        // The permanent animation package indexes a clip by its checksum plus the reference skeleton checksum.
        var clipKey = unchecked(RigKey + IdleKey);
        var clipBytes = ReadMember(sources, "pak/perm_anims/perm_anims.pak.psp", ".ska", clipKey, 664, token);
        if (BinaryPrimitives.ReadUInt32LittleEndian(clipBytes) != SkaThawParser.ThawVersion ||
            BinaryPrimitives.ReadUInt32LittleEndian(clipBytes.AsSpan(4)) != IdleFlags)
        {
            throw new InvalidDataException("Invalid Project 8 PSP Ped_M_Idle1 animation header.");
        }

        var table = SkaCompressTable.TryLoad(
            ReadFile(sources, "anims/standardkeyq.bin", token), ReadFile(sources, "anims/standardkeyt.bin", token))
            ?? throw new InvalidDataException("Invalid Project 8 PSP animation key tables.");
        var idle = SkaFile.Parse(clipBytes, table);
        if (idle.BoneTracks.Length != rig.Bones.Length || !float.IsFinite(idle.Duration) || idle.Duration <= 0 ||
            idle.CustomKeys.Length != 0)
        {
            throw new InvalidDataException("The Project 8 PSP model-select idle does not match its source rig.");
        }

        token.ThrowIfCancellationRequested();
        return (rig, idle);
    }

    private static bool HasModelIdle(QbFile models, string modelName, uint profileKey, CancellationToken token)
    {
        var functionKey = Key.HashLower("create_pro_model_set");
        var items = models.Items.Where(item => item.Kind == QbItemKind.Script && item.NameChecksum == functionKey)
            .Take(2).ToArray();
        if (items is not [var function])
        {
            return false;
        }

        var tokens = models.Tokens;
        var found = false;
        for (var i = function.StartTokenIndex + 2; i + 3 < function.EndTokenIndex; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!IsLineEnd(tokens[i - 1]) || !Thps3ProQb.Named(tokens[i], "make_select_view_model_line") ||
                !Thps3ProQb.Named(tokens[i + 1], "text") || tokens[i + 2].Type != QbTokenType.Equals ||
                tokens[i + 3].Type != QbTokenType.String || tokens[i + 3].StringValue != modelName)
            {
                continue;
            }

            if (found || i + 16 >= function.EndTokenIndex ||
                !Names(i + 4, "profile", profileKey) ||
                !Names(i + 7, "animLoadScript", Key.HashLower("animload_THPS7_Human")) ||
                !Names(i + 10, "SkeletonName", RigKey) || !Names(i + 13, "defaultAnim", IdleKey) ||
                !EndsModelRow(i + 16))
            {
                return false;
            }

            found = true;
        }

        return found;

        // The Barker and Jason rows repeat the same skeleton name after the idle.
        bool EndsModelRow(int index) => IsLineEnd(tokens[index]) ||
            (index + 3 < function.EndTokenIndex && Names(index, "SkeletonName", RigKey) && IsLineEnd(tokens[index + 3]));

        bool Names(int fieldIndex, string field, uint value) =>
            Thps3ProQb.Named(tokens[fieldIndex], field) && tokens[fieldIndex + 1].Type == QbTokenType.Equals &&
            tokens[fieldIndex + 2].Type == QbTokenType.Name && tokens[fieldIndex + 2].NameChecksum == value;
    }

    private static bool IsLineEnd(QbToken token) => token.Type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber;

    private static byte[] ReadMember(PspRemixParkSources sources, string path, string type, uint assetKey,
        int length, CancellationToken token)
    {
        var source = sources.FindFile(path) ?? throw new InvalidDataException($"Missing Project 8 PSP package '{path}'.");
        var typeKey = Key.HashLower(type);
        return PspProject8ParkPackage.ReadPackage(source, package =>
        {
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
        }, token) ?? throw new InvalidDataException($"Missing or invalid Project 8 PSP asset {assetKey:X8} in '{path}'.");
    }

    private static byte[] ReadFile(PspRemixParkSources sources, string path, CancellationToken token) =>
        PspRemixParkSources.ReadSmall(sources.FindFile(path) ??
            throw new InvalidDataException($"Missing Project 8 PSP animation input '{path}'."), token);
}
