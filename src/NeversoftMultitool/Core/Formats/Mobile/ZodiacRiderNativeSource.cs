// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Resolves the retail rider and its selected texture page from the same THSL archive.</summary>
internal sealed record ZodiacRiderNativeSource(int? ClipIndex = null, int OutfitIndex = 0)
    : ModelNativeSource(ModelSourceKind.ZodiacRider)
{
    internal const string ModelBankName = "modldata.lvc";
    internal const string TextureBankName = "textures.lvc";
    internal const int OpeningClipIndex = 146;
    // The pane advances at an explicit 60 updates/s for inspection. Two initial
    // native updates advance one stored tick; gameplay update cadence is variable.
    internal const float InspectionTicksPerSecond = 30f;
    internal const string TimingEvidence =
        "Holds the original frame at each source tick, sampled at 30 ticks/s for inspection. Native gameplay update cadence varies.";
    private const int MaximumMemberBytes = 4 * 1024 * 1024;

    internal static ArchiveAssetSource? Find(ArchiveAssetBackend archive)
    {
        if (archive.Type != ArchiveAssetType.Zodiac)
        {
            return null;
        }

        var models = archive.FindAllByName(ModelBankName);
        var textures = archive.FindAllByName(TextureBankName);
        return models is [var model] && model.FullName.Equals(ModelBankName, StringComparison.OrdinalIgnoreCase) &&
               model.Size is > 0 and <= MaximumMemberBytes &&
               textures is [var texture] && texture.FullName.Equals(TextureBankName, StringComparison.OrdinalIgnoreCase) &&
               texture.Size is > 0 and <= MaximumMemberBytes
            ? new ArchiveAssetSource(archive, model)
            : null;
    }

    internal static string DocumentName(int outfitIndex) => outfitIndex == 0
        ? "zodiac_hawk"
        : FormattableString.Invariant($"zodiac_outfit_{outfitIndex:D2}");

    internal static ModelDocument Read(AssetSource source, CancellationToken token, int? clipIndex = null,
        int outfitIndex = 0) => ReadDocument(source, clipIndex, outfitIndex, openingPose: false, token);

    internal static ModelDocument ReadOpeningPose(AssetSource source, int outfitIndex, CancellationToken token) =>
        ReadDocument(source, clipIndex: null, outfitIndex, openingPose: true, token);

    private static ModelDocument ReadDocument(AssetSource source, int? clipIndex, int outfitIndex, bool openingPose,
        CancellationToken token)
    {
        var model = ReadModel(source, token);
        var appearance = ZodiacRiderAppearance.TryCreate(model.Data, outfit: outfitIndex, board: 0) ??
                         throw new InvalidDataException("The Zodiac model bank does not contain the retail rider.");
        token.ThrowIfCancellationRequested();
        var textures = ((ArchiveAssetSource)source).TryReadSameDirectoryCompanion(TextureBankName) ??
                       throw new InvalidDataException("The original Zodiac rider texture bank is missing.");
        var page = appearance.BuildPage(ZodiacLvc.Decompress(textures, token));
        token.ThrowIfCancellationRequested();
        var baseFrame = openingPose ? ReadOpeningFrame(model) : (int?)null;
        return ZodiacModelDocument.Build(model, clipIndex, InspectionTicksPerSecond, page, outfitIndex,
            token: token, rider: new ZodiacRiderNativeSource(openingPose ? OpeningClipIndex : clipIndex, outfitIndex),
            baseFrame: baseFrame);
    }

    private static int ReadOpeningFrame(GbaThps4RiderModel.ModelInfo model)
    {
        var clips = GbaThps4RiderModel.ReadClips(model);
        if (clips.Count <= OpeningClipIndex || clips[OpeningClipIndex].TickCount == 0)
        {
            throw new InvalidDataException("The original Zodiac rider startup clip is missing.");
        }
        return GbaThps4RiderModel.ClipFrames(model, clips[OpeningClipIndex])[0];
    }

    internal static GbaThps4RiderModel.ModelInfo ReadModel(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source is not ArchiveAssetSource member || Find(member.Backend) is not { } match || match.Entry != member.Entry)
        {
            throw new InvalidDataException("The Zodiac rider requires its original model and texture banks in THSL.dat.");
        }

        return ZodiacModelBank.Parse(ZodiacLvc.Decompress(member.ReadBytes(), token), token)[0].Model;
    }
}
