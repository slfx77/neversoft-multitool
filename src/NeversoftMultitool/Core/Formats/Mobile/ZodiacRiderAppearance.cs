using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Explicit full-outfit and board records from Zodiac's audited ARM image.</summary>
public sealed partial class ZodiacRiderAppearance
{
    public const int OutfitCount = 36;
    public const int BoardCount = 190;
    public const int OutfitDirectoryOffset = 0xA23A0;
    public const int BoardDirectoryOffset = 0xA28D4;
    public const string TextureBankSha256 = "fdba40745546448147b562d5d944658421f7f3adc0467bd603aee0e7fa80a391";
    private const string RiderSha256 = "cb6f692b6515643585f983ff3ae8f178a42b8a5eb1963c6ced31e0f1589cf82b";

    private ZodiacRiderAppearance(Outfit outfit, Board board)
    {
        SelectedOutfit = outfit with { RawWords = outfit.RawWords.ToArray(), Parts = outfit.Parts.ToArray() };
        SelectedBoard = board;
    }

    public Outfit SelectedOutfit { get; }
    public Board SelectedBoard { get; }

    public static ZodiacRiderAppearance? TryCreate(byte[] modelPayload, int outfit = 0, int board = 0)
    {
        ArgumentNullException.ThrowIfNull(modelPayload);
        if ((uint)outfit >= OutfitCount)
        {
            throw new ArgumentOutOfRangeException(nameof(outfit));
        }

        if ((uint)board >= BoardCount)
        {
            throw new ArgumentOutOfRangeException(nameof(board));
        }

        if (modelPayload.Length != 1848248 || Convert.ToHexStringLower(SHA256.HashData(modelPayload)) != RiderSha256)
        {
            return null;
        }

        return new ZodiacRiderAppearance(OutfitTable[outfit], BoardTable[board]);
    }

    /// <summary>Native descriptor word0 is a label index; stored offsets can be stale and are never used.</summary>
    public GbaRiderPage BuildPage(byte[] textureBank)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(textureBank)) != TextureBankSha256)
        {
            throw new InvalidDataException("Native Zodiac outfit bindings require the audited texture bank revision");
        }

        var entries = ZodiacTextureBank.Parse(textureBank);
        var parts = SelectedOutfit.Parts.Append(SelectedBoard.Part).ToArray();
        foreach (var part in parts)
        {
            var index = part.PaletteLabelIndex / 2;
            if ((part.PaletteLabelIndex & 1) != 0 || part.ArtLabelIndex != part.PaletteLabelIndex + 1
                                                  || index >= entries.Count || entries[index].Name != part.Name ||
                                                  !entries[index].IsGbaPage)
            {
                throw new InvalidDataException(
                    "Native Zodiac outfit label does not resolve to its expected indexed page");
            }
        }

        return ZodiacTextureBank.BuildPage(entries, parts.Select(part => (part.Part, part.Name)));
    }

    public SelectedFace[] ReadSelectedFaces(GbaThps4RiderModel.ModelInfo model)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(model.Data)) != RiderSha256)
        {
            throw new InvalidDataException("Native Zodiac face selection requires its audited rider payload");
        }

        model = GbaThps4RiderModel.TryParsePayload(model.Data)
                ?? throw new InvalidDataException("Known Zodiac rider failed structural validation");
        var faces = new List<SelectedFace>();
        var ordinary = GbaThps4RiderModel.ReadFaces(model);
        var cursor = 0;
        foreach (var part in model.Parts)
        {
            var alternate = SelectedOutfit.AlternatePart == part.Index;
            for (var i = 0; i < part.FaceCount; i++)
            {
                var offset = alternate ? 0xB80 + i * 12 : model.FaceBankOffset + (cursor + i) * 12;
                var face = alternate ? ReadExtraFace(model.Data, offset, part.Index) : ordinary[cursor + i];
                if ((SelectedOutfit.FaceMask & (1 << face.Flag)) != 0)
                {
                    faces.Add(new SelectedFace(part.Index, i, offset, alternate, face));
                }
            }

            cursor += part.FaceCount;
        }

        return faces.ToArray();
    }

    private static GbaThps4RiderModel.Face ReadExtraFace(byte[] data, int offset, int part)
    {
        var record = data.AsSpan(offset, 12);
        if (record[0] >= 20 || record[1] >= 20 || record[2] >= 20)
        {
            throw new InvalidDataException("Zodiac alternate face exceeds its 20 authored vertices");
        }

        return new GbaThps4RiderModel.Face(part, record[0], record[1], record[2],
            new GbaThps4RiderModel.TexCoord(record[4], record[5]),
            new GbaThps4RiderModel.TexCoord(record[6], record[7]),
            new GbaThps4RiderModel.TexCoord(record[8], record[9]), record[10], record[11]);
    }

    public sealed record PartBinding(
        int Part,
        string Name,
        int RecordOffset,
        int ArtDescriptorOffset,
        int ArtLabelIndex,
        int StoredArtOffset,
        int PaletteDescriptorOffset,
        int PaletteLabelIndex,
        int StoredPaletteOffset);

    public sealed record Outfit(
        int Index,
        int RecordOffset,
        byte FaceMask,
        int? AlternatePart,
        uint[] RawWords,
        PartBinding[] Parts);

    public sealed record Board(int Index, int OwnerIndex, int LocalIndex, PartBinding Part);

    public sealed record SelectedFace(
        int Part,
        int PartFaceIndex,
        int SourceOffset,
        bool Alternate,
        GbaThps4RiderModel.Face Face);
}
