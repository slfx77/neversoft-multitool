using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>The twelve standard pro selections in the North American American Sk8land cartridge.</summary>
internal static class NdsSkaterCatalog
{
    // ARM9 offsets in revision 0 (AH9E). The player constructor uses the same profile index
    // for the body model-record pointer and deck-name pointer, and a fixed record for the board.
    private const int ProfileTable = 0xe1c34;
    private const int BodyTable = 0x106760;
    private const int DeckTable = 0x108dfc;
    private const int AnimationTable = 0xed5c0;
    private const int BoardRecord = 0x10dc20;
    private const int ProfileCount = 12;
    private const int ProfileStride = 48;
    private const uint SkaterSet = 0xa4754788;
    private const uint BoardId = 0xf0f188a8;
    // Overlay 10's skater_select_spawn passes 0x43 to the composite animation setter (0x0216e710).
    // Each component streams "%d.animation" with the selector minus one (ARM9 0x0206b254).
    private const int SelectionClip = 66;

    /// <summary>The two original archive sources borrow the caller's cartridge lifetime.</summary>
    internal sealed record Entry(string Id, string DisplayName, string AuthoredName, ArchiveAssetSource Source,
        ArchiveAssetSource BoardSource, string DeckTextureName, int? PoseClipIndex, int PoseFrameCount)
    {
        internal bool Matches(string selector) =>
            Id.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
            DisplayName.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
            AuthoredName.Equals(selector, StringComparison.OrdinalIgnoreCase);
    }

    internal static IReadOnlyList<Entry> ReadCartridge(ArchiveAssetBackend cart, ExploreSourceLifetime owner,
        CancellationToken token, ArchiveAssetBackend? openedGob = null)
    {
        token.ThrowIfCancellationRequested();
        if (cart.Type != ArchiveAssetType.Nds || cart.FindByPath("_system/header.bin") is not { } headerEntry)
            return [];
        var header = cart.ReadEntryBytes(headerEntry);
        if (header.Length < 0x30 || !header.AsSpan(0, 16).SequenceEqual("TH SK8LAND\0\0AH9E"u8) ||
            header[0x1e] != 0 || cart.FindByPath("_system/arm9.bin") is not { } executable ||
            cart.FindByPath("vvobj/generated/gob/main.gob") is not { } container)
            return [];

        var code = cart.ReadEntryBytes(executable);
        if (code.Length != Word(header, 0x2c) || code.Length < BoardRecord + 32 ||
            !IsModel(code, BoardRecord, BoardId, 8)) return [];
        var profiles = ReadProfiles(code, Word(header, 0x28));
        if (profiles.Count == 0) return [];
        var gob = openedGob ?? owner.OpenNested(cart, container, token);
        if (gob is not { Type: ArchiveAssetType.Gob } || !ReferenceEquals(gob.FileSystem.Parent, cart.FileSystem) ||
            !gob.DisplayPath.Equals($"{cart.DisplayPath}::{container.FullName}", StringComparison.OrdinalIgnoreCase) ||
            Geometry(gob, BoardId) is not { } board || !board.CompanionExists(NdsModelSet.TextureBankName(SkaterSet)[2..]))
            return [];

        var boardHasSelection = board.CompanionExists(NdsModelSet.ClipName(SkaterSet, BoardId, SelectionClip)[2..]);
        var frameCount = Word(code, AnimationTable + (SelectionClip + 1) * 8 + 4);
        if (frameCount is 0 or > 65536) return [];
        var entries = new List<Entry>(profiles.Count);
        foreach (var profile in profiles)
        {
            token.ThrowIfCancellationRequested();
            if (Geometry(gob, profile.ModelId) is not { } body) continue;
            var hasSelection = boardHasSelection &&
                               body.CompanionExists(NdsModelSet.ClipName(SkaterSet, profile.ModelId, SelectionClip)[2..]);
            entries.Add(new(profile.Id, profile.Name, profile.ModelName, body, board, profile.DeckName,
                hasSelection ? SelectionClip : null, (int)frameCount));
        }
        return entries;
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
