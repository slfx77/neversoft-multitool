// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Resolves the default retail rider and its texture page from the same THSL archive.</summary>
internal sealed record ZodiacRiderNativeSource() : ModelNativeSource(ModelSourceKind.ZodiacRider)
{
    internal const string ModelBankName = "modldata.lvc";
    internal const string TextureBankName = "textures.lvc";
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

    internal static ModelDocument Read(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source is not ArchiveAssetSource member || Find(member.Backend) is not { } match || match.Entry != member.Entry)
        {
            throw new InvalidDataException("The Zodiac rider requires its original model and texture banks in THSL.dat.");
        }

        var models = ZodiacModelBank.Parse(ZodiacLvc.Decompress(member.ReadBytes(), token), token);
        var model = models[0].Model;
        var appearance = ZodiacRiderAppearance.TryCreate(model.Data, outfit: 0, board: 0) ??
                         throw new InvalidDataException("The Zodiac model bank does not contain the retail rider.");
        token.ThrowIfCancellationRequested();
        var textures = member.TryReadSameDirectoryCompanion(TextureBankName) ??
                       throw new InvalidDataException("The original Zodiac rider texture bank is missing.");
        var page = appearance.BuildPage(ZodiacLvc.Decompress(textures, token));
        token.ThrowIfCancellationRequested();
        return ZodiacModelDocument.Build(model, clip: null, page: page, token: token, rider: new ZodiacRiderNativeSource());
    }
}
