// SPDX-License-Identifier: 0BSD
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Visible clips of the selected THPS4 handset sheet, in original BOX order.</summary>
internal static class Thps4J2MeTextureSet
{
    private static readonly ConditionalWeakTable<AssetSource, Thps4J2MeSprite[]> Sets = new();

    internal static IReadOnlyList<Thps4J2MeSprite> Read(AssetSource source, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var sprites = Sets.GetValue(source, static selected =>
        {
            if (!Thps4J2MeSceneFile.HasOriginalSpriteReader(selected))
                return [];
            return Thps4J2MeSpriteFile.Read(selected).Sprites.Where(sprite => sprite.Pixels.Length != 0).ToArray();
        });
        token.ThrowIfCancellationRequested();
        return sprites;
    }

    internal static TextureExtractionResult Export(TextureExtractionRequest request, CancellationToken token)
    {
        var source = request.Source;
        var sprites = Read(source, token);
        if (sprites.Count == 0)
            return new(0, 0, false, false, "No visible THPS4 handset sprites in this table.");
        var relative = string.IsNullOrEmpty(request.RelativePath) ? request.FileName : request.RelativePath;
        var directory = StandardImagePaths.GetBankDirectory(request.OutputDirectory, relative, request.CreateSubdirectories);
        var stem = Path.GetFileNameWithoutExtension(source.EntryName);
        string?[] originals = source is ArchiveAssetSource member ? [member.Backend.ArchivePath] :
            [source.FileSystemPath, source.TryResolveCompanionPath(stem + ".png"), source.TryResolveCompanionPath(stem + ".seq"),
             source.TryResolveCompanionPath("i.class"), source.TryResolveCompanionPath("j.class")];
        var protectedSources = TransactionalOutputFile.PrepareSources(originals, token);
        var written = 0;
        foreach (var sprite in sprites)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(directory, $"sprite_{sprite.Index:D3}.png");
            if (File.Exists(target)) continue;
            TransactionalOutputFile.WriteTransactionally(target, protectedSources,
                temp => ImageWriter.WritePng(temp, sprite.Width, sprite.Height, sprite.Pixels), token);
            written++;
        }
        return new(sprites.Count, written, written == 0, true);
    }
}
