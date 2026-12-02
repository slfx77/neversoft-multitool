// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Visible BOX crops and original SEQ steps of a single handset sheet.</summary>
internal sealed class Thps4J2MeTextureSet
{
    private static readonly ConditionalWeakTable<AssetSource, Thps4J2MeTextureSet> Sets = new();
    private readonly Thps4J2MeSpriteFile? _file;
    private readonly string?[] _originals = [];
    private readonly IReadOnlyList<Thps4J2MeSprite> _visible = [];

    private Thps4J2MeTextureSet(AssetSource source)
    {
        Stem = Path.GetFileNameWithoutExtension(source.EntryName);
        if (!Thps4J2MeSceneFile.HasOriginalSpriteReader(source))
        {
            return;
        }
        _file = Thps4J2MeSpriteFile.Read(source);
        _visible = _file.Sprites.Where(sprite => sprite.Pixels.Length != 0).ToArray();
        _originals = source is ArchiveAssetSource member ? [member.Backend.ArchivePath] :
            [source.FileSystemPath, source.TryResolveCompanionPath(Stem + ".png"), source.TryResolveCompanionPath(Stem + ".seq"),
             source.TryResolveCompanionPath("i.class"), source.TryResolveCompanionPath("j.class")];
    }

    internal string Stem { get; }
    internal IReadOnlyList<Thps4J2MeAnimation> Sequences => _file?.Animations ?? [];

    internal static Thps4J2MeTextureSet Open(AssetSource source, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var set = Sets.GetValue(source, static selected => new Thps4J2MeTextureSet(selected));
        token.ThrowIfCancellationRequested();
        return set;
    }

    internal static IReadOnlyList<Thps4J2MeSprite> Read(AssetSource source, CancellationToken token = default) =>
        Open(source, token)._visible;

    internal static string GetSpriteFileName(int index) => $"sprite_{index:D3}.png";

    internal DecodedImage RenderStep(int sequence, int step)
    {
        var animation = Sequences[sequence];
        var canvas = _file!.GetCanvas(animation);
        return RenderFrame(animation.Frames[step], canvas);
    }

    private DecodedImage RenderFrame(int sprite, Thps4J2MeCanvas canvas) =>
        new(canvas.Width, canvas.Height, _file!.RenderFrame(sprite, canvas));

    internal void ExportStep(string path, int sequence, int step, CancellationToken token)
    {
        var image = RenderStep(sequence, step);
        TransactionalOutputFile.WriteTransactionally(path, _originals,
            temp => ImageWriter.WritePng(temp, image.Width, image.Height, image.Pixels.ToArray()), token);
    }

    internal void ExportSequence(string path, int sequence, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var animation = Sequences[sequence];
        var canvas = _file!.GetCanvas(animation);
        TransactionalOutputFile.WriteTransactionally(path, _originals, temp =>
        {
            using var zip = ZipFile.Open(temp, ZipArchiveMode.Create);
            for (var step = 0; step < animation.Frames.Count; step++)
            {
                token.ThrowIfCancellationRequested();
                var image = RenderFrame(animation.Frames[step], canvas);
                var entry = zip.CreateEntry(FormattableString.Invariant($"step_{step:D3}.png"), CompressionLevel.NoCompression);
                using var output = entry.Open();
                PngExporter.WriteAsync(image, output, token).GetAwaiter().GetResult();
            }
        }, token);
    }

    internal static TextureExtractionResult Export(TextureExtractionRequest request, CancellationToken token)
    {
        var source = request.Source;
        var set = Open(source, token);
        var sprites = set._visible;
        if (sprites.Count == 0)
            return new(0, 0, false, false, "No visible THPS4 handset sprites in this table.");
        var relative = string.IsNullOrEmpty(request.RelativePath) ? request.FileName : request.RelativePath;
        var directory = StandardImagePaths.GetBankDirectory(request.OutputDirectory, relative, request.CreateSubdirectories);
        var protectedSources = TransactionalOutputFile.PrepareSources(set._originals, token);
        var written = 0;
        foreach (var sprite in sprites)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(directory, GetSpriteFileName(sprite.Index));
            if (File.Exists(target)) continue;
            TransactionalOutputFile.WriteTransactionally(target, protectedSources,
                temp => ImageWriter.WritePng(temp, sprite.Width, sprite.Height, sprite.Pixels), token);
            written++;
        }
        return new(sprites.Count, written, written == 0, true);
    }
}
