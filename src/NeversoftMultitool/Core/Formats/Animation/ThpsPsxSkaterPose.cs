// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NameHash = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Binds the owning release's player-select bank to the stock outfit's original part order.</summary>
internal static class ThpsPsxSkaterPose
{
    private const int PartCount = 19;
    private const uint Hier = 0x52454948;

    internal static PsxAnimationClip? TryRead(AssetSource source, PsxMeshFile model, ThpsPsxRoster.Entry entry,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (model is not { Version: 4, IsSuperModel: true, HasHierarchy: true } ||
            model.Objects.Count != PartCount || model.MeshNameHashes.Length != PartCount)
            return null;

        var modelName = Path.GetFileName(source.EntryName.Replace('\\', '/'));
        if (!modelName.Equals(entry.GameplayFile, StringComparison.OrdinalIgnoreCase)) return null;
        if (entry.Game == ThpsPsxRoster.Release.Thps1)
        {
            if (!entry.SelectBankFile.Equals(PsxSkaterSelectPose.GetBankFileName(modelName), StringComparison.OrdinalIgnoreCase))
                return null;
            var selectPose = PsxSkaterSelectPose.TryRead(source, model, token);
            return selectPose is null ? null : new PsxAnimationClip(PsxSkaterSelectPose.ClipName, selectPose);
        }
        var data = source.TryReadRelativeCompanion(ThpsPsxRoster.FrontEndBank);
        var bankNames = ReadNames(ThpsPsxRoster.FrontEndBank);
        var targetNames = ReadNames(modelName);
        token.ThrowIfCancellationRequested();
        if (data is null || bankNames is null || targetNames is null ||
            !TryReadBank(data, entry, out var names, out var parents, out var samples) ||
            !TryGetRoles(bankNames, names, out var bankRoles) ||
            !TryGetRoles(targetNames, model.MeshNameHashes, out var targetRoles, entry))
            return null;

        // THPS2 playsel.bin +0x2E68 / SLUS 0x80068C70 and THPS4 SLUS 0x8006D8EC /
        // playsel.bin +0x386C bind the lowercased PSH suffix after the first underscore.
        // The bank uses burnq_* names even for other players and may reorder their parts.
        var order = new int[PartCount];
        foreach (var (role, bone) in bankRoles)
        {
            if (!targetRoles.TryGetValue(role, out order[bone])) return null;
        }
        if (!targetRoles.TryGetValue("pelvis", out var pelvis) || !targetRoles.TryGetValue("board", out var board))
            return null;
        var mappedParents = new int[PartCount];
        for (var bone = 0; bone < PartCount; bone++)
        {
            var target = order[bone];
            var parent = parents[bone];
            mappedParents[target] = parent == bone ? -1 : order[parent];
            // Body data leaves the board as a second root. The menu animation
            // moves it relative to the pelvis. Preserve both hierarchies so the
            // standard channel writer solves the board into the model's own rig.
            var targetParent = model.Objects[target].ParentIndex;
            if (target == board ? targetParent != -1 || mappedParents[target] != pelvis :
                targetParent != mappedParents[target]) return null;
        }

        // The pose writer recursively visits the runtime parent chain. It must
        // terminate at the actual pelvis for every part, including both wheels.
        if (mappedParents[pelvis] != -1) return null;
        foreach (var mapped in order)
        {
            var ancestor = mapped;
            for (var depth = 0; ancestor >= 0 && ancestor != pelvis && depth < PartCount; depth++)
                ancestor = mappedParents[ancestor];
            if (ancestor != pelvis) return null;
        }

        try
        {
            var pose = PsxAnimDecoder.Decode(samples.Span, PartCount, entry.SelectFrames);
            token.ThrowIfCancellationRequested();
            return new PsxAnimationClip(PsxSkaterSelectPose.ClipName,
                PsxAnimationBoneMap.Remap(pose, new PsxAnimationBoneRemap(order), PartCount), mappedParents);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        PshFile? ReadNames(string fileName) =>
            source.TryReadRelativeCompanion(Path.ChangeExtension(fileName, ".psh")) is { } psh ? PshFile.Parse(psh) : null;
    }

    private static bool TryGetRoles(PshFile psh, uint[] hashes, out Dictionary<string, int> roles,
        ThpsPsxRoster.Entry? outfit = null)
    {
        roles = new Dictionary<string, int>(PartCount, StringComparer.Ordinal);
        if (psh.Bones.Count != PartCount) return false;
        for (var bone = 0; bone < PartCount; bone++)
        {
            var name = psh.GetBoneName(bone);
            if (name is null) return false;
            // The THPS4 muska2.psh parent comments preserve the original "Muska_" prefix.
            // All 18 non-head mesh checksums use it; the head is authored as "muska_head".
            var hashName = outfit is { Game: ThpsPsxRoster.Release.Thps4, GameplayFile: "muska2.psx" } &&
                           name.StartsWith("muska_", StringComparison.Ordinal) && name != "muska_head"
                ? "M" + name[1..] : name;
            if (NameHash.Hash(hashName) != hashes[bone]) return false;
            var split = name.IndexOf('_');
            if (split <= 0 || split == name.Length - 1 || !roles.TryAdd(name[(split + 1)..], bone)) return false;
        }
        return true;
    }

    private static bool TryReadBank(byte[] data, ThpsPsxRoster.Entry entry, out uint[] names, out int[] parents,
        out ReadOnlyMemory<byte> samples)
    {
        names = [];
        parents = [];
        samples = default;
        const int meshCount = 12 + PartCount * 36;
        if (data.Length < meshCount + 4 + PartCount * 4 || Word(data, 0) != 0x00020004 ||
            Word(data, 8) != PartCount || Word(data, meshCount) != PartCount ||
            !PsxMeshFile.TryGetChunk(data, PsxMeshFile.HierChunkV2Tag, out var bank, out var bankSize) ||
            !PsxMeshFile.TryGetChunk(data, Hier, out var hier, out var hierSize) || hierSize != 40 ||
            bankSize < 36 || bank + bankSize != hier - 8 ||
            data.Length - (hier + hierSize) < 4 + 4 * PartCount || Word(data, hier + hierSize) != uint.MaxValue)
            return false;

        // The four menu slots share one compressed pool. Limit the decoder to
        // this player's slot so a truncated stream cannot borrow bytes from the next clip.
        const int slotCount = 4;
        if ((uint)entry.SelectSlot >= slotCount || Word(data, bank) != slotCount) return false;
        for (var slot = 0; slot < slotCount; slot++)
        {
            if (Word(data, bank + 8 + slot * 8) != ThpsPsxRoster.FrontEndFrames(entry.Game, slot))
                return false;
        }
        var record = bank + 4 + entry.SelectSlot * 8;
        var start = Word(data, record);
        var end = entry.SelectSlot + 1 == slotCount ? (uint)bankSize : Word(data, record + 8);
        if (Word(data, record + 4) != entry.SelectFrames ||
            start < 36 || end <= start || end > bankSize) return false;
        samples = data.AsMemory(bank + (int)start, (int)(end - start));
        names = new uint[PartCount];
        parents = new int[PartCount];
        for (var bone = 0; bone < PartCount; bone++)
        {
            names[bone] = Word(data, hier + hierSize + 4 + bone * 4);
            parents[bone] = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(hier + bone * 2));
            if (parents[bone] >= PartCount) return false;
        }
        return true;
    }

    private static uint Word(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
}
