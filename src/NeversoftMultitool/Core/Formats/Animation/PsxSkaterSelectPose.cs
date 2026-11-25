using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NameHash = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Reads the single character-select animation from an original THPS1 PlayStation roster pair.</summary>
internal static class PsxSkaterSelectPose
{
    internal const string ClipName = "Character select";
    internal const int SampleTick = 0;
    internal const float SampleTimeSeconds = SampleTick / PsxAnimationBank.DefaultPreviewFps;
    private const int BoneCount = 19;
    private const int SelectFrames = 29;
    private const uint HierTag = 0x52454948;

    // The gameplay and menu filenames do not follow one suffix rule. The part prefix is recorded in each bank.
    private static readonly Skater[] Roster =
    [
        new("hawk", "hawk_fe", "hawk"), new("burnq", "burnq_fe", "burnq"),
        new("campb", "campb_fe", "campbell"), new("glif", "glif_fe", "glifberg"),
        new("lasek", "lasek_fe", "lasek"), new("muska", "muska_fe", "muska"),
        new("rowley", "rowley_f", "rowley"), new("rynld", "rynld_fe", "reynolds"),
        new("steamr", "steamr_f", "steamer"), new("thomas", "thomas_f", "thomas"),
        new("fatcop", "fatcop_f", "fatcop"), new("skater", "skater_f", "soldier")
    ];

    internal static string? GetBankFileName(string entryName) => FindSkater(entryName)?.SelectFile;
    internal static string? GetGameplayFileName(string entryName) => FindSkater(entryName)?.GameFile;
    internal static string? GetHeadPartName(string entryName) => FindSkater(entryName)?.HeadName;

    /// <summary>Prefers each original THPS1 disc bank over the same actor extracted beside CD.WAD or under CD/.</summary>
    internal static void SelectDiscSources(ArchiveAssetBackend disc, Dictionary<string, AssetSource> selected,
        CancellationToken token)
    {
        if (disc.Type != ArchiveAssetType.Wad ||
            !Path.GetFileName(disc.ArchivePath).Equals("CD.WAD", StringComparison.OrdinalIgnoreCase)) return;
        var root = Path.GetDirectoryName(disc.ArchivePath)!;
        var extracted = Path.Combine(root, Path.GetFileNameWithoutExtension(disc.ArchivePath));
        foreach (var skater in Roster)
        {
            token.ThrowIfCancellationRequested();
            // The PS1 HED lists the banks at its root. Preserve occurrence ambiguity, including case aliases.
            var games = RootEntries(skater.GameFile);
            var menus = RootEntries(skater.SelectFile);
            if (games.Length > 1 || menus.Length > 1 || games.Length + menus.Length == 0) continue;

            var key = Path.Combine(extracted, skater.GameFile);
            var flat = Path.Combine(root, skater.GameFile);
            selected.Remove(flat, out var loose);
            var bank = games.FirstOrDefault() ?? menus[0];
            // Prefer a complete extracted copy over either half of an incomplete disc pair.
            if (games.Length == 0 || menus.Length == 0)
            {
                if (selected.TryGetValue(key, out var sibling) && HasSelectPose(sibling, skater.SelectFile)) continue;
                if (loose is not null && HasSelectPose(loose, skater.SelectFile))
                {
                    selected[key] = loose;
                    continue;
                }
            }
            selected[key] = new ArchiveAssetSource(disc, bank);
        }

        ArchiveEntry[] RootEntries(string name) => disc.FindAllByName(name)
            .Where(entry => entry.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();

        static bool HasSelectPose(AssetSource source, string menuName) => source is FileSystemAssetSource file &&
            (file.EntryName.Equals(menuName, StringComparison.OrdinalIgnoreCase) || file.FindRelativeCompanionPath(menuName) is not null);
    }

    internal static PsxAnimation? TryRead(AssetSource source, CancellationToken token) => Read(source, null, null, token);

    /// <summary>Uses the model already parsed from the selected source, so gameplay models read only their menu companion.</summary>
    internal static PsxAnimation? TryRead(AssetSource source, PsxMeshFile selectedModel, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(selectedModel);
        return Read(source, selectedModel, null, token);
    }

    /// <summary>Loads the optional original menu action during ordinary model import, reusing the selected bank's bytes.</summary>
    internal static PsxAnimationClip? ReadOptionalClip(AssetSource source, PsxMeshFile selectedModel, byte[] selectedBytes,
        CancellationToken token)
    {
        try
        {
            var pose = Read(source, selectedModel, selectedBytes, token);
            return pose is null ? null : new PsxAnimationClip(ClipName, pose);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // An inaccessible optional menu sibling still leaves a usable standalone gameplay model.
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static PsxAnimation? Read(AssetSource source, PsxMeshFile? selectedModel, byte[]? selectedBytes, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        var skater = FindSkater(source.EntryName);
        if (skater == null)
            return null;

        var isFrontEnd = FileName(source.EntryName).Equals(skater.SelectFile, StringComparison.OrdinalIgnoreCase);
        if (selectedModel != null && (selectedModel.Version != 4 || !selectedModel.HasHierarchy ||
            !selectedModel.IsSuperModel || selectedModel.Objects.Count != BoneCount || selectedModel.MeshNameHashes.Length != BoneCount))
            return null;

        var bankData = isFrontEnd ? selectedBytes ?? source.ReadBytes() : source.TryReadRelativeCompanion(skater.SelectFile);
        token.ThrowIfCancellationRequested();
        if (bankData == null || !TryReadBank(bankData, skater, true, out var menuRig, out var animation))
            return null;

        if (selectedModel != null)
        {
            if (!menuRig.Names.SequenceEqual(selectedModel.MeshNameHashes) ||
                !menuRig.Parents.SequenceEqual(selectedModel.Objects.Select(part => part.ParentIndex)))
                return null;
        }
        else if (!isFrontEnd)
        {
            var selected = source.ReadBytes();
            token.ThrowIfCancellationRequested();
            if (!TryReadBank(selected, skater, false, out var gameRig, out _) ||
                !menuRig.Names.SequenceEqual(gameRig.Names) || !menuRig.Parents.SequenceEqual(gameRig.Parents))
                return null;
        }

        try
        {
            var pose = PsxAnimDecoder.Decode(animation.Span, BoneCount, SelectFrames, out _);
            token.ThrowIfCancellationRequested();
            return pose;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static bool TryReadBank(byte[] data, Skater skater, bool frontEnd, out Rig rig,
        out ReadOnlyMemory<byte> animation)
    {
        rig = default;
        animation = default;
        // Roster banks have nineteen 36-byte object records, nineteen meshes, and a HIER immediately
        // followed by the stop tag and the ordered mesh names. Super render slots use mesh order.
        const int meshCountOffset = 12 + BoneCount * 36;
        if (data.Length < meshCountOffset + 4 + BoneCount * 4 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x00020004 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)) != BoneCount ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(meshCountOffset)) != BoneCount ||
            !PsxMeshFile.TryGetChunk(data, HierTag, out var hier, out var hierSize) || hierSize != 40 ||
            !PsxMeshFile.TryGetChunk(data, PsxMeshFile.HierChunkV2Tag, out var bank, out var bankSize) ||
            bankSize < 12 || bank + bankSize != hier - 8)
            return false;

        var stop = hier + hierSize;
        if (data.Length - stop < 4 + BoneCount * 4 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(stop)) != uint.MaxValue)
            return false;
        var names = data.AsSpan(stop + 4, BoneCount * 4);
        var parts = new uint[BoneCount];
        var parents = new int[BoneCount];
        for (var slot = 0; slot < BoneCount; slot++)
        {
            parts[slot] = BinaryPrimitives.ReadUInt32LittleEndian(names[(slot * 4)..]);
            var parent = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(hier + 2 * slot));
            if (parts[slot] == 0 || parent >= BoneCount)
                return false;
            parents[slot] = parent == slot ? -1 : parent;
        }
        if (!parts.Contains(skater.HeadHash) || !parts.Contains(skater.PelvisHash) ||
            parts.Distinct().Count() != BoneCount || !IsSingleTree(parents))
            return false;
        rig = new Rig(parts, parents);

        var streams = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(bank));
        if (!frontEnd)
            return streams > 1; // The gameplay bank carries multiple named-by-index slots.
        if (streams != 1)
            return false;
        var slotOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(bank + 4));
        var frames = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(bank + 8));
        var tween = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(bank + 10));
        if (slotOffset < 12 || slotOffset >= bankSize || frames != SelectFrames || tween != 0)
            return false;
        // Bound the existing v2 decoder to its own chunk; bad input cannot read into HIER or textures.
        animation = data.AsMemory(bank + (int)slotOffset, bankSize - (int)slotOffset);
        return true;
    }

    private static bool IsSingleTree(int[] parents)
    {
        if (parents.Count(parent => parent == -1) != 1)
            return false;
        foreach (var parent in parents)
        {
            var ancestor = parent;
            for (var depth = 0; depth < parents.Length && ancestor >= 0; depth++)
                ancestor = parents[ancestor];
            if (ancestor >= 0)
                return false;
        }
        return true;
    }

    private readonly record struct Rig(uint[] Names, int[] Parents);

    private static Skater? FindSkater(string entryName)
    {
        var file = FileName(entryName);
        return Array.Find(Roster, skater => file.Equals(skater.GameFile, StringComparison.OrdinalIgnoreCase) ||
            file.Equals(skater.SelectFile, StringComparison.OrdinalIgnoreCase));
    }

    private static string FileName(string entryName) => Path.GetFileName(entryName.Replace('\\', '/'));

    private sealed class Skater(string gameStem, string selectStem, string prefix)
    {
        internal string GameFile { get; } = gameStem + ".psx";
        internal string SelectFile { get; } = selectStem + ".psx";
        internal string HeadName { get; } = prefix + "_head";
        internal uint HeadHash { get; } = NameHash.Hash(prefix + "_head");
        internal uint PelvisHash { get; } = NameHash.Hash(prefix + "_pelvis");
    }
}
