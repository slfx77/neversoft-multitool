using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>The fixed roster selections in supported North American DS cartridges.</summary>
internal static class NdsSkaterCatalog
{
    // ARM9 offsets in revision 0 (AH9E). The player constructor uses the same profile index
    // for the body model-record pointer and deck-name pointer, and a fixed record for the board.
    private const int ProfileTable = 0xe1c34;
    private const int BodyTable = 0x106760;
    private const int DeckTable = 0x108dfc;
    private const int AnimationTable = 0xed5c0;
    private const int IndexedClipCount = 225;
    private const int BoardRecord = 0x10dc20;
    private const int ProfileCount = 12;
    private const int ProfileStride = 48;
    private const uint SkaterSet = 0xa4754788;
    private const uint BoardId = 0xf0f188a8;
    // Overlay 10's skater_select_spawn passes 0x43 to the composite animation setter (0x0216e710).
    // Each component streams "%d.animation" with the selector minus one (ARM9 0x0206b254).
    private const int SelectionClip = 66;

    // ARM9 offsets in Downhill Jam revision 0 (AWKE). The fixed appearance branch
    // indexes seven body descriptors and chooses the first deck in each pair.
    private const int DownhillJamProfileTable = 0xd2b64;
    private const int DownhillJamBodyTable = 0xd3528;
    private const int DownhillJamDeckTable = 0xd3cd0;
    private const int DownhillJamBoardRecord = 0xe53a0;
    private const int DownhillJamAnimationTable = 0xd13b0;
    private const int DownhillJamIndexedClipCount = 231;
    private const int DownhillJamProfileCount = 7;
    private const int DownhillJamProfileStride = 28;
    private const uint DownhillJamSkaterSet = 0x4a687e17;
    private const int UncompressedSelectionClip = 57;
    private const uint UncompressedBoardSet = DownhillJamSkaterSet;
    private const uint UncompressedBoardId = 0x58562b47;
    private const uint UncompressedDeckBank = 0xfcb00a34;
    private const uint UncompressedBodyAnimation = 0x3247d895;
    private const uint UncompressedBoardAnimation = 0x88b0ae41;

    // ARM9 offsets in Proving Ground revision 0 (YT9E). Fixed menu profiles
    // use class 0 records for three separate body parts.
    private const int ProvingGroundProfiles = 0x92d80;
    private const int ProvingGroundProfileStride = 0x30;
    private const int ProvingGroundBodyTable = 0x949c4;
    private const int ProvingGroundBodyClassTable = 0xb51a4;
    private const int ProvingGroundBodyStride = 0x24;
    private const int ProvingGroundDeckTable = 0x94900;
    private const int ProvingGroundBoardRecord = 0xa31f4;
    private const int ProvingGroundAnimationTable = 0x91718;
    private const int ProvingGroundIndexedClipCount = 214;
    private const uint ProvingGroundBodySet = 0x14b3290d;
    private const uint ProvingGroundSkinBank = 0xc573e72c;

    /// <summary>The original archive sources borrow the caller's cartridge lifetime.</summary>
    internal sealed record Entry(string Id, string DisplayName, string AuthoredName, ArchiveAssetSource Source,
        ArchiveAssetSource BoardSource, string DeckTextureName, int? PoseClipIndex, int PoseFrameCount,
        IReadOnlyList<UncompressedPart>? UncompressedParts = null, bool DownhillJamMenu = false,
        bool ProvingGroundMenu = false)
    {
        internal IReadOnlyList<int>? IndexedFrameCounts { get; init; }

        internal bool Matches(string selector) =>
            Id.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
            DisplayName.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
            AuthoredName.Equals(selector, StringComparison.OrdinalIgnoreCase);
    }

    internal sealed record UncompressedPart(string Prefix, ArchiveAssetSource Mesh, ArchiveAssetSource Bones,
        ArchiveAssetSource Animation, uint? TextureBankId = null, string? TextureName = null,
        NdsProvingGroundPaletteBank.Remap? PaletteOverride = null);

    internal static IReadOnlyList<Entry> ReadCartridge(ArchiveAssetBackend cart, ExploreSourceLifetime owner,
        CancellationToken token, ArchiveAssetBackend? openedGob = null)
    {
        token.ThrowIfCancellationRequested();
        if (cart.Type != ArchiveAssetType.Nds || cart.FindByPath("_system/header.bin") is not { } headerEntry)
            return [];
        var header = cart.ReadEntryBytes(headerEntry);
        if (header.Length < 0x30 || header[0x1e] != 0)
        {
            return [];
        }
        var isSk8land = header.AsSpan(0, 16).SequenceEqual("TH SK8LAND\0\0AH9E"u8);
        var isDownhillJam = header.AsSpan(0, 16).SequenceEqual("DOWNHILL JAMAWKE"u8);
        var isProvingGround = header.AsSpan(0, 16).SequenceEqual("TONY HAWK PGYT9E"u8);
        var containerPath = isProvingGround ? "gob/mainUS.gob" : "vvobj/generated/gob/main.gob";
        if ((!isSk8land && !isDownhillJam && !isProvingGround) ||
            cart.FindByPath("_system/arm9.bin") is not { } executable ||
            cart.FindByPath(containerPath) is not { } container)
        {
            return [];
        }

        var code = cart.ReadEntryBytes(executable);
        if (code.Length != Word(header, 0x2c))
        {
            return [];
        }
        var addressBase = Word(header, 0x28);
        if (isDownhillJam)
        {
            return ReadDownhillJam(cart, owner, openedGob, container, code, addressBase, token);
        }
        if (isProvingGround)
        {
            return ReadProvingGround(cart, owner, openedGob, container, code, addressBase, token);
        }
        if (code.Length < BoardRecord + 32 || !IsModel(code, BoardRecord, BoardId, 8))
        {
            return [];
        }
        var profiles = ReadProfiles(code, addressBase);
        if (profiles.Count == 0) return [];
        var gob = OpenGob(cart, owner, openedGob, container, token);
        if (gob is null ||
            Geometry(gob, BoardId) is not { } board || !board.CompanionExists(NdsModelSet.TextureBankName(SkaterSet)[2..]))
        {
            return [];
        }

        var boardHasSelection = board.CompanionExists(NdsModelSet.ClipName(SkaterSet, BoardId, SelectionClip)[2..]);
        var frameCounts = ReadIndexedFrameCounts(code, AnimationTable, IndexedClipCount);
        if (frameCounts[SelectionClip] == 0) return [];
        var entries = new List<Entry>(profiles.Count);
        foreach (var profile in profiles)
        {
            token.ThrowIfCancellationRequested();
            if (Geometry(gob, profile.ModelId) is not { } body) continue;
            var hasSelection = boardHasSelection &&
                               body.CompanionExists(NdsModelSet.ClipName(SkaterSet, profile.ModelId, SelectionClip)[2..]);
            entries.Add(new Entry(profile.Id, profile.Name, profile.ModelName, body, board, profile.DeckName,
                hasSelection ? SelectionClip : null, frameCounts[SelectionClip]) { IndexedFrameCounts = frameCounts });
        }
        return entries;
    }

    private static int[] ReadIndexedFrameCounts(byte[] code, int table, int clipCount)
    {
        var counts = new int[clipCount];
        for (var index = 0; index < counts.Length; index++)
        {
            // The executable clock addresses the original selector, one above the physical clip name.
            var count = Word(code, table + (index + 1) * 8 + 4);
            counts[index] = count is > 0 and <= 65536 ? (int)count : 0;
        }
        return counts;
    }

    private static ArchiveAssetBackend? OpenGob(ArchiveAssetBackend cart, ExploreSourceLifetime owner,
        ArchiveAssetBackend? openedGob, ArchiveEntry container, CancellationToken token)
    {
        var gob = openedGob ?? owner.OpenNested(cart, container, token);
        return gob is { Type: ArchiveAssetType.Gob } && ReferenceEquals(gob.FileSystem.Parent, cart.FileSystem) &&
               gob.DisplayPath.Equals($"{cart.DisplayPath}::{container.FullName}", StringComparison.OrdinalIgnoreCase)
            ? gob : null;
    }

    private static List<Entry> ReadDownhillJam(ArchiveAssetBackend cart, ExploreSourceLifetime owner,
        ArchiveAssetBackend? openedGob, ArchiveEntry container, byte[] code, uint addressBase, CancellationToken token)
    {
        if (addressBase != 0x02000000 || code.Length < DownhillJamBoardRecord + 36 ||
            !IsDownhillJamModel(code, DownhillJamBoardRecord, UncompressedBoardAnimation) ||
            Word(code, DownhillJamBoardRecord + 4) != UncompressedBoardId)
        {
            return [];
        }

        var frameCounts = ReadIndexedFrameCounts(code, DownhillJamAnimationTable, DownhillJamIndexedClipCount);
        var frameCount = frameCounts[UncompressedSelectionClip];
        if (frameCount != 88)
        {
            return [];
        }
        var gob = OpenGob(cart, owner, openedGob, container, token);
        if (gob is null || ReadUncompressedPart(gob, DownhillJamSkaterSet, UncompressedBoardId,
                UncompressedBoardAnimation, "board_") is not { } board)
        {
            return [];
        }

        var entries = new List<Entry>(DownhillJamProfileCount);
        var modelIds = new HashSet<uint> { UncompressedBoardId };
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < DownhillJamProfileCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var profile = DownhillJamProfileTable + index * DownhillJamProfileStride;
            var name = ReadString(code, Word(code, profile), addressBase);
            var authoredName = ReadString(code, Word(code, profile + 4), addressBase);
            var deck = ReadString(code, Word(code, DownhillJamDeckTable + (2 * index + 1) * 8), addressBase);
            var model = ReadOffset(code, Word(code, DownhillJamBodyTable + index * 4), addressBase, 36);
            if (name is null || authoredName is null || deck is null ||
                !deck.StartsWith("deck_textures._", StringComparison.Ordinal) ||
                model < 0 || !IsDownhillJamModel(code, model, UncompressedBodyAnimation))
            {
                return [];
            }

            var split = name.LastIndexOf(' ');
            if (split <= 0 || split == name.Length - 1)
            {
                return [];
            }
            var id = name[(split + 1)..].ToLowerInvariant();
            var modelId = Word(code, model + 4);
            if (modelId == 0 || !modelIds.Add(modelId) || !ids.Add(id))
            {
                return [];
            }
            if (ReadUncompressedPart(gob, DownhillJamSkaterSet, modelId, UncompressedBodyAnimation, "body_") is not { } body)
            {
                continue;
            }

            var deckPart = board with { TextureBankId = UncompressedDeckBank, TextureName = deck };
            entries.Add(new(id, name, authoredName, body.Mesh, board.Mesh, deck, UncompressedSelectionClip,
                frameCount, [body, deckPart], DownhillJamMenu: true) { IndexedFrameCounts = frameCounts });
        }
        return entries;
    }

    private static List<Entry> ReadProvingGround(ArchiveAssetBackend cart, ExploreSourceLifetime owner,
        ArchiveAssetBackend? openedGob, ArchiveEntry container, byte[] code, uint addressBase, CancellationToken token)
    {
        if (addressBase != 0x02000000 || code.Length < ProvingGroundBodyClassTable + 4 ||
            Word(code, ProvingGroundBodyClassTable) != addressBase + ProvingGroundBodyTable ||
            !IsProvingGroundModel(code, ProvingGroundBoardRecord, UncompressedBoardSet, UncompressedBoardId,
                UncompressedBoardAnimation))
        {
            return [];
        }

        var frameCounts = ReadIndexedFrameCounts(code, ProvingGroundAnimationTable, ProvingGroundIndexedClipCount);
        var frameCount = frameCounts[UncompressedSelectionClip];
        if (frameCount != 88)
        {
            return [];
        }
        var gob = OpenGob(cart, owner, openedGob, container, token);
        if (gob is null ||
            FindGobMember(gob, NdsModelSet.TextureBankName(ProvingGroundSkinBank)) is null ||
            FindGobMember(gob, NdsModelSet.TextureBankName(UncompressedDeckBank)) is null ||
            FindGobMember(gob, ".\\CASPalettes.SAC") is not { } swatchSource ||
            NdsProvingGroundPaletteBank.Read(swatchSource.ReadBytes()) is not { } swatches ||
            ReadUncompressedPart(gob, UncompressedBoardSet, UncompressedBoardId, UncompressedBoardAnimation, "board_") is not { } board)
        {
            return [];
        }

        var roster = new List<Entry>(NdsProvingGroundPreset.ProfileCount);
        var cursor = NdsProvingGroundPreset.FirstInstruction;
        for (var profile = 0; profile < NdsProvingGroundPreset.ProfileCount; profile++)
        {
            token.ThrowIfCancellationRequested();
            if (!NdsProvingGroundPreset.TryRead(code, addressBase, profile, ref cursor, out var preset))
            {
                return [];
            }

            var label = ProvingGroundProfiles + ProvingGroundProfileStride * profile;
            var name = ReadString(code, Word(code, label), addressBase);
            var authoredName = ReadString(code, Word(code, label + 4), addressBase);
            var deck = ReadString(code, Word(code, ProvingGroundDeckTable + 8 * preset.Deck), addressBase);
            if (name is null || authoredName is null || deck is null || !deck.StartsWith("deck_textures._", StringComparison.Ordinal))
            {
                return [];
            }
            var split = name.LastIndexOf(' ');
            if (split <= 0 || split == name.Length - 1)
            {
                return [];
            }

            var parts = ReadProvingGroundBody(gob, code, addressBase, preset, swatches);
            if (parts is null)
            {
                continue;
            }
            parts.Add(board with { TextureBankId = UncompressedDeckBank, TextureName = deck });
            var id = name[(split + 1)..].ToLowerInvariant();
            roster.Add(new(id, name, authoredName, parts[0].Mesh, board.Mesh, deck, UncompressedSelectionClip,
                frameCount, parts, ProvingGroundMenu: true) { IndexedFrameCounts = frameCounts });
        }
        return roster;
    }

    private static List<UncompressedPart>? ReadProvingGroundBody(ArchiveAssetBackend gob, byte[] code,
        uint addressBase, NdsProvingGroundPreset preset, NdsProvingGroundPaletteBank swatches)
    {
        ReadOnlySpan<string> prefixes = ["head_", "torso_", "legs_"];
        var parts = new List<UncompressedPart>(prefixes.Length + 1);
        for (var index = 0; index < prefixes.Length; index++)
        {
            var data = ProvingGroundBodyTable + preset.Parts[index] * ProvingGroundBodyStride;
            var model = ReadOffset(code, Word(code, data + 8), addressBase, 28);
            var texture = ReadString(code, Word(code, data + 12), addressBase);
            var palette = swatches.Resolve(code, addressBase, index, preset.SkinPalette, preset.ComponentPalettes[index]);
            if (model < 0 || Word(code, data) != index || texture is null || palette is null ||
                !texture.StartsWith("cas_textures._Pro_", StringComparison.Ordinal))
            {
                return null;
            }
            var modelId = Word(code, model + 4);
            if (modelId == 0 || !IsProvingGroundModel(code, model, ProvingGroundBodySet, modelId, UncompressedBodyAnimation) ||
                ReadUncompressedPart(gob, ProvingGroundBodySet, modelId, UncompressedBodyAnimation, prefixes[index]) is not { } part)
            {
                return null;
            }
            parts.Add(part with { TextureBankId = ProvingGroundSkinBank, TextureName = texture, PaletteOverride = palette });
        }
        return parts;
    }

    private static bool IsDownhillJamModel(byte[] code, int offset, uint animation) =>
        Word(code, offset) == DownhillJamSkaterSet && Word(code, offset + 8) == DownhillJamSkaterSet &&
        Word(code, offset + 12) == animation && Word(code, offset + 32) == 8;

    private static bool IsProvingGroundModel(byte[] code, int offset, uint set, uint modelId, uint animation) =>
        Word(code, offset) == set && Word(code, offset + 4) == modelId && Word(code, offset + 8) == set &&
        Word(code, offset + 12) == animation && Word(code, offset + 24) == 4;

    private static UncompressedPart? ReadUncompressedPart(ArchiveAssetBackend gob, uint set, uint modelId,
        uint animation, string prefix)
    {
        if (FindGobMember(gob, NdsModelSet.GeometryName(set, modelId)) is not { } mesh ||
            FindGobMember(gob, $".\\{set:x8}.{modelId:x8}.bones.bin") is not { } bones ||
            FindGobMember(gob, $".\\{animation:x8}.animation.bin") is not { } library)
        {
            return null;
        }
        return new(prefix, mesh, bones, library);
    }

    private static ArchiveAssetSource? FindGobMember(ArchiveAssetBackend gob, string name)
    {
        var key = GobNames.Hash(name);
        var members = gob.Entries.Where(entry => entry.Crc == key).Take(2).ToArray();
        return members is [var member] ? new(gob, member) : null;
    }

    private sealed record Profile(string Id, string Name, string ModelName, uint ModelId, string DeckName);

    private static IReadOnlyList<Profile> ReadProfiles(byte[] code, uint addressBase)
    {
        var profiles = new List<Profile>(ProfileCount);
        var modelIds = new HashSet<uint>();
        for (var i = 0; i < ProfileCount; i++)
        {
            var profileOffset = ProfileTable + i * ProfileStride;
            var name = ReadString(code, Word(code, profileOffset), addressBase);
            var deck = ReadString(code, Word(code, DeckTable + i * 4), addressBase);
            if (name is null || deck is null) return [];
            var split = name.LastIndexOf(' ');
            if (split <= 0 || split == name.Length - 1) return [];
            var surname = name[(split + 1)..];
            var modelName = name == "Tony Hawk" ? "proTony" : "pro" + surname;
            var modelId = NdsSetNames.Hash(modelName);
            var modelOffset = ReadOffset(code, Word(code, BodyTable + i * 4), addressBase, 32);
            if (modelOffset < 0 || !IsModel(code, modelOffset, modelId, 4) || !modelIds.Add(modelId) ||
                !deck.Equals($"deck_textures._prodeck{surname}1_bmp", StringComparison.OrdinalIgnoreCase))
                return [];
            profiles.Add(new(surname.ToLowerInvariant(), name, modelName, modelId, deck));
        }
        return profiles;
    }

    private static bool IsModel(byte[] code, int offset, uint modelId, uint classFlags) =>
        Word(code, offset) == SkaterSet && Word(code, offset + 4) == modelId &&
        Word(code, offset + 8) == SkaterSet && Word(code, offset + 28) == classFlags;

    private static ArchiveAssetSource? Geometry(ArchiveAssetBackend gob, uint modelId)
    {
        var members = gob.FileSystem.FindAllByName(NdsModelSet.GeometryName(SkaterSet, modelId)[2..]);
        return members.Count == 1 ? new(gob, members[0]) : null;
    }

    private static string? ReadString(byte[] code, uint pointer, uint addressBase)
    {
        var offset = ReadOffset(code, pointer, addressBase, 1);
        if (offset < 0) return null;
        var name = code.AsSpan(offset, Math.Min(64, code.Length - offset));
        var length = name.IndexOf((byte)0);
        return length > 0 && !name[..length].ContainsAnyExceptInRange((byte)32, (byte)126)
            ? Encoding.ASCII.GetString(name[..length]) : null;
    }

    private static int ReadOffset(byte[] code, uint pointer, uint addressBase, int required)
    {
        var offset = (long)pointer - addressBase;
        return offset >= 0 && offset <= code.Length - required ? (int)offset : -1;
    }

    private static uint Word(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
}
