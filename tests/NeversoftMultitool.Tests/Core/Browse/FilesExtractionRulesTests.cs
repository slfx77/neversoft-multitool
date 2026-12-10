// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Browse;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     N3c: what Extract does with each checked file, as BMT's Extraction page decides it (owner ruling of 2026-12-08:
///     it extracts by default, conversion is an option, and "Do not convert common formats" keeps regular common files
///     as they are), and the header probe that decides "regular".
/// </summary>
public sealed class FilesExtractionRulesTests
{
    /// <summary>The page as it opens: nothing converts.</summary>
    private static readonly FilesExtractionChoices Off = FilesExtractionChoices.Default;

    /// <summary>Every section converts and keeps common formats, as the boxes start.</summary>
    private static readonly FilesExtractionChoices ConvertKeeping = new(ConvertTextures: true,
        KeepCommonTextures: true, ConvertBitmaps: true, KeepCommonBitmaps: true, ConvertAudio: true,
        ConvertVideos: true, ArchiveContents: false);

    /// <summary>Every section converts and keeps nothing.</summary>
    private static readonly FilesExtractionChoices ConvertAll = ConvertKeeping with
    {
        KeepCommonTextures = false,
        KeepCommonBitmaps = false
    };

    /// <summary>A regular file: the header names the format, one image.</summary>
    private static readonly FilesFileFacts Regular = new(true, 0);

    /// <summary>Kinds come from the name and media; a TIFF has both picture kinds until its levels are read.</summary>
    [Fact]
    public void KindsFollowTheNameAndMedia()
    {
        var container = Node("skater.psx", BrowseMedia.Texture | BrowseMedia.Model);
        var member = new BrowseNode("tex0", "skater.psx/tex0",
            new BrowseClassification(BrowseNodeKind.Member, BrowseMedia.Texture, false), null, container,
            Of("skater.psx/tex0"));
        Assert.Equal(FilesExtractionKinds.Texture, FilesExtractionRules.KindsOf(container));
        Assert.Equal(FilesExtractionKinds.Texture, FilesExtractionRules.KindsOf(member));
        Assert.Equal(FilesExtractionKinds.Texture, Kinds("logo.png", BrowseMedia.Texture | BrowseMedia.Bitmap));
        Assert.Equal(FilesExtractionKinds.Texture, Kinds("sky.bmp", BrowseMedia.Texture | BrowseMedia.Bitmap));
        foreach (var name in new[] { "splash.gif", "photo.jpg", "title.tga", "legal.rle", "title_h.zlb" })
        {
            Assert.Equal(FilesExtractionKinds.Bitmap, Kinds(name, BrowseMedia.Bitmap));
        }

        Assert.Equal(FilesExtractionKinds.Texture | FilesExtractionKinds.Bitmap, Kinds("bake.tif", BrowseMedia.Bitmap));
        Assert.Equal(FilesExtractionKinds.Video, Kinds("intro.sfd", BrowseMedia.Video));
        Assert.Equal(FilesExtractionKinds.Audio, Kinds("COMPILED.XA", BrowseMedia.Audio));
        Assert.Equal(FilesExtractionKinds.Texture | FilesExtractionKinds.Audio,
            Kinds("game.gba", BrowseMedia.Texture | BrowseMedia.Audio, BrowseNodeKind.Archive));
        var bank = Node("sfx.vab", BrowseMedia.Audio);
        var sound = new BrowseNode("0", "sfx.vab/0", new BrowseClassification(BrowseNodeKind.Member, BrowseMedia.Audio,
            false), null, bank, Of("sfx.vab/0"));
        Assert.Equal(FilesExtractionKinds.Audio, FilesExtractionRules.KindsOf(sound));
        // A cart member has the cart's kinds too: either section's box can decide the cart's route.
        var cart = Node("game.gba", BrowseMedia.Texture | BrowseMedia.Audio, BrowseNodeKind.Archive);
        var picture = new BrowseNode("0", "game.gba/0", new BrowseClassification(BrowseNodeKind.Member,
            BrowseMedia.Texture, false), null, cart, Of("game.gba/0"));
        Assert.Equal(FilesExtractionKinds.Texture | FilesExtractionKinds.Audio, FilesExtractionRules.KindsOf(picture));
        Assert.Equal(FilesExtractionKinds.Archive, Kinds("CD.WAD", BrowseMedia.None, BrowseNodeKind.Archive));
        Assert.Equal(FilesExtractionKinds.Texture, Kinds("game.gba", BrowseMedia.Texture, BrowseNodeKind.Archive));
        Assert.Equal(FilesExtractionKinds.None, Kinds("readme.txt", BrowseMedia.None));
        Assert.Equal(FilesExtractionKinds.None, Kinds("board.ddm", BrowseMedia.Model));
        Assert.Equal(FilesExtractionKinds.None, FilesExtractionRules.KindsOf(container.Parent!));
    }

    /// <summary>The common formats are the seven suffixes; TGA and the game formats never are.</summary>
    [Fact]
    public void CommonFormatsAreTheSevenSuffixes()
    {
        foreach (var name in new[] { "a.png", "a.BMP", "a.gif", "a.jpg", "a.JPEG", "a.tif", "a.tiff" })
        {
            Assert.True(FilesExtractionRules.IsCommonFormatName(name), name);
        }

        foreach (var name in new[] { "a.tga", "a.rle", "a.psx", "a.png.ps2", "a.img.ps2", "png" })
        {
            Assert.False(FilesExtractionRules.IsCommonFormatName(name), name);
        }
    }

    /// <summary>
    ///     A file is read before it is written only where its route depends on its bytes: a TIFF while either picture
    ///     section converts, a common format while its section converts and keeps common formats.
    /// </summary>
    [Fact]
    public void FactsAreNeededOnlyWhereTheRouteDependsOnThem()
    {
        var tiff = Node("bake.tif", BrowseMedia.Bitmap);
        Assert.False(FilesExtractionRules.NeedsFacts(tiff, Off));
        Assert.True(FilesExtractionRules.NeedsFacts(tiff, Off with { ConvertTextures = true }));
        Assert.True(FilesExtractionRules.NeedsFacts(tiff, Off with { ConvertBitmaps = true }));
        Assert.True(FilesExtractionRules.NeedsFacts(tiff, ConvertAll));
        var png = Node("logo.png", BrowseMedia.Texture | BrowseMedia.Bitmap);
        Assert.False(FilesExtractionRules.NeedsFacts(png, Off));
        Assert.True(FilesExtractionRules.NeedsFacts(png, ConvertKeeping));
        Assert.False(FilesExtractionRules.NeedsFacts(png, ConvertAll));
        var gif = Node("splash.gif", BrowseMedia.Bitmap);
        Assert.True(FilesExtractionRules.NeedsFacts(gif, ConvertKeeping));
        Assert.False(FilesExtractionRules.NeedsFacts(gif, ConvertKeeping with { ConvertBitmaps = false }));
        Assert.False(FilesExtractionRules.NeedsFacts(Node("title.tga", BrowseMedia.Bitmap), ConvertKeeping));
        Assert.False(FilesExtractionRules.NeedsFacts(Node("skater.psx", BrowseMedia.Texture), ConvertKeeping));
        Assert.False(FilesExtractionRules.NeedsFacts(Node("intro.sfd", BrowseMedia.Video), ConvertKeeping));
    }

    /// <summary>With every Convert box off, as the page opens, every file is written as it is.</summary>
    [Fact]
    public void EveryBoxOffWritesEveryFileAsItIs()
    {
        foreach (var (name, media) in new[]
                 {
                     ("skater.psx", BrowseMedia.Texture), ("logo.png", BrowseMedia.Texture | BrowseMedia.Bitmap),
                     ("splash.gif", BrowseMedia.Bitmap), ("title.tga", BrowseMedia.Bitmap),
                     ("bake.tif", BrowseMedia.Bitmap), ("intro.sfd", BrowseMedia.Video),
                     ("readme.txt", BrowseMedia.None)
                 })
        {
            Assert.Equal(FilesExtractionRoute.Original,
                FilesExtractionRules.Route(Node(name, media), Off, new FilesFileFacts(false, 3)));
        }
    }

    /// <summary>A regular PNG is kept while its section keeps common formats; an irregular one converts.</summary>
    [Fact]
    public void TexturesConvertUnlessARegularCommonFormatIsKept()
    {
        var png = Node("logo.png", BrowseMedia.Texture | BrowseMedia.Bitmap);
        Assert.Equal(FilesExtractionRoute.Original, FilesExtractionRules.Route(png, ConvertKeeping, Regular));
        Assert.Equal(FilesExtractionRoute.Textures, FilesExtractionRules.Route(png, ConvertAll, Regular));
        Assert.Equal(FilesExtractionRoute.Textures, FilesExtractionRules.Route(png, ConvertKeeping, default));
        Assert.Equal(FilesExtractionRoute.Textures,
            FilesExtractionRules.Route(Node("skater.psx", BrowseMedia.Texture), ConvertKeeping, Regular));
    }

    /// <summary>A regular GIF is kept while its section keeps common formats; a TGA is never common.</summary>
    [Fact]
    public void BitmapsConvertUnlessARegularCommonFormatIsKept()
    {
        var gif = Node("splash.gif", BrowseMedia.Bitmap);
        Assert.Equal(FilesExtractionRoute.Original, FilesExtractionRules.Route(gif, ConvertKeeping, Regular));
        Assert.Equal(FilesExtractionRoute.Bitmaps, FilesExtractionRules.Route(gif, ConvertAll, Regular));
        Assert.Equal(FilesExtractionRoute.Bitmaps, FilesExtractionRules.Route(gif, ConvertKeeping, default));
        Assert.Equal(FilesExtractionRoute.Bitmaps,
            FilesExtractionRules.Route(Node("title.tga", BrowseMedia.Bitmap), ConvertKeeping, Regular));
    }

    /// <summary>
    ///     A TIFF with mip levels is a texture: Convert textures governs it and it is never common, and it converts
    ///     through the bitmap converter. A single-image TIFF is a bitmap and may be kept as a common format.
    /// </summary>
    [Fact]
    public void ATiffWithMipLevelsIsATexture()
    {
        var tiff = Node("bake.tif", BrowseMedia.Bitmap);
        var chain = new FilesFileFacts(false, 3);
        Assert.Equal(FilesExtractionRoute.Bitmaps,
            FilesExtractionRules.Route(tiff, Off with { ConvertTextures = true, KeepCommonTextures = true }, chain));
        Assert.Equal(FilesExtractionRoute.Original,
            FilesExtractionRules.Route(tiff, Off with { ConvertBitmaps = true, KeepCommonBitmaps = false }, chain));
        var single = new FilesFileFacts(true, 1);
        Assert.Equal(FilesExtractionRoute.Original,
            FilesExtractionRules.Route(tiff, Off with { ConvertBitmaps = true }, single));
        Assert.Equal(FilesExtractionRoute.Bitmaps,
            FilesExtractionRules.Route(tiff, Off with { ConvertBitmaps = true, KeepCommonBitmaps = false }, single));
        Assert.Equal(FilesExtractionRoute.Original,
            FilesExtractionRules.Route(tiff, Off with { ConvertTextures = true }, single));
    }

    /// <summary>A video converts with Convert videos; a model, a text file and an archive are always copied.</summary>
    [Fact]
    public void VideosConvertAndOtherFilesAreCopied()
    {
        Assert.Equal(FilesExtractionRoute.Videos,
            FilesExtractionRules.Route(Node("intro.sfd", BrowseMedia.Video), ConvertKeeping, default));
        Assert.Equal(FilesExtractionRoute.Original,
            FilesExtractionRules.Route(Node("intro.sfd", BrowseMedia.Video), ConvertKeeping with
            {
                ConvertVideos = false
            }, default));
        foreach (var node in new[]
                 {
                     Node("board.ddm", BrowseMedia.Model), Node("readme.txt", BrowseMedia.None),
                     Node("CD.WAD", BrowseMedia.None, BrowseNodeKind.Archive)
                 })
        {
            Assert.Equal(FilesExtractionRoute.Original, FilesExtractionRules.Route(node, ConvertAll, default));
        }
    }

    /// <summary>
    ///     Audio converts with Convert audio. A GBA cart, pictures and music, converts with the textures while they
    ///     convert, else with the audio.
    /// </summary>
    [Fact]
    public void AudioConvertsAndACartTakesOneRoute()
    {
        var xa = Node("COMPILED.XA", BrowseMedia.Audio);
        Assert.Equal(FilesExtractionRoute.Audio, FilesExtractionRules.Route(xa, ConvertKeeping, default));
        Assert.Equal(FilesExtractionRoute.Original,
            FilesExtractionRules.Route(xa, ConvertKeeping with { ConvertAudio = false }, default));
        Assert.Equal(FilesExtractionRoute.Original, FilesExtractionRules.Route(xa, Off, default));
        var cart = Node("game.gba", BrowseMedia.Texture | BrowseMedia.Audio, BrowseNodeKind.Archive);
        Assert.Equal(FilesExtractionRoute.Textures, FilesExtractionRules.Route(cart, ConvertKeeping, default));
        Assert.Equal(FilesExtractionRoute.Audio,
            FilesExtractionRules.Route(cart, ConvertKeeping with { ConvertTextures = false }, default));
        Assert.Equal(FilesExtractionRoute.Original,
            FilesExtractionRules.Route(cart, Off with { ConvertVideos = true, ConvertBitmaps = true }, default));
        // A video's sound travels with it.
        Assert.Equal(FilesExtractionRoute.Original,
            FilesExtractionRules.Route(Node("intro.sfd", BrowseMedia.Video), Off with { ConvertAudio = true },
                default));
    }

    /// <summary>
    ///     A cart the textures take is converted by the audio too while Convert audio is on; with it off, or with
    ///     Convert textures off, it takes one route.
    /// </summary>
    [Fact]
    public void ACartWithBothConversionsOnIsInBothParts()
    {
        var cart = Node("game.gba", BrowseMedia.Texture | BrowseMedia.Audio, BrowseNodeKind.Archive);
        var picture = Node("title.img.ps2", BrowseMedia.Texture);
        var none = new Dictionary<BrowseNode, FilesFileFacts>();
        var both = FilesExtractionRules.Split([cart, picture], ConvertKeeping, none);
        Assert.Equal([cart, picture], both.Textures);
        Assert.Equal([cart], both.Audio);
        var texturesOnly = FilesExtractionRules.Split([cart], ConvertKeeping with { ConvertAudio = false }, none);
        Assert.Equal([cart], texturesOnly.Textures);
        Assert.Empty(texturesOnly.Audio);
        var audioOnly = FilesExtractionRules.Split([cart], ConvertKeeping with { ConvertTextures = false }, none);
        Assert.Empty(audioOnly.Textures);
        Assert.Equal([cart], audioOnly.Audio);
    }

    /// <summary>The split keeps tree order in each part; a container whose members are checked appears once.</summary>
    [Fact]
    public async Task SplitKeepsTreeOrderAndEachContainerOnce()
    {
        await using var folder = BrowseTestFolder.Create();
        var root = new BrowseNode("Root", string.Empty, BrowseClassification.Folder, null, null,
            new SourceRootOrigin("test:"));
        var bank = Node("items.psx", BrowseMedia.Texture, BrowseNodeKind.File, root);
        BrowseNode[] members =
        [
            new("tex0", "items.psx/tex0", new BrowseClassification(BrowseNodeKind.Member, BrowseMedia.Texture, false),
                null, bank, Of("items.psx/tex0")),
            new("tex1", "items.psx/tex1", new BrowseClassification(BrowseNodeKind.Member, BrowseMedia.Texture, false),
                null, bank, Of("items.psx/tex1"))
        ];
        bank.Kind = BrowseNodeKind.Container;
        bank.SetChildren(members);
        var logo = Node("logo.png", BrowseMedia.Texture | BrowseMedia.Bitmap, BrowseNodeKind.File, root);
        var title = Node("title.tga", BrowseMedia.Bitmap, BrowseNodeKind.File, root);
        var intro = Node("intro.sfd", BrowseMedia.Video, BrowseNodeKind.File, root);
        var board = Node("board.ddm", BrowseMedia.Model, BrowseNodeKind.File, root);
        var music = Node("music.xa", BrowseMedia.Audio, BrowseNodeKind.File, root);
        root.SetChildren([title, logo, intro, bank, board, music]);
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), root);
        checks.Set([members[0], members[1], logo, title, intro, board, music], true);
        var files = checks.CaptureFiles(false);
        Assert.Equal([board, intro, bank, logo, music, title], files);
        var split = FilesExtractionRules.Split(files, ConvertAll, new Dictionary<BrowseNode, FilesFileFacts>());
        Assert.Equal([board], split.Originals);
        Assert.Equal([bank, logo], split.Textures);
        Assert.Equal([title], split.Bitmaps);
        Assert.Equal([music], split.Audio);
        Assert.Equal([intro], split.Videos);
        var kept = FilesExtractionRules.Split(files, ConvertKeeping,
            new Dictionary<BrowseNode, FilesFileFacts>(ReferenceEqualityComparer.Instance) { [logo] = Regular });
        Assert.Equal([board, logo], kept.Originals);
        Assert.Equal([bank], kept.Textures);
    }

    /// <summary>Standard PNG, BMP, GIF and JPEG bytes under their own names are regular.</summary>
    [Fact]
    public void TheProbeReadsRegularStandardFiles()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(new FilesFileFacts(true, 0), Probe("logo.png", Encode(static (image, output) =>
            image.SaveAsPng(output)), token));
        Assert.Equal(new FilesFileFacts(true, 0), Probe("sky.BMP", Encode(static (image, output) =>
            image.SaveAsBmp(output)), token));
        Assert.Equal(new FilesFileFacts(true, 0), Probe("splash.gif", Encode(static (image, output) =>
            image.SaveAsGif(output)), token));
        Assert.Equal(new FilesFileFacts(true, 0), Probe("photo.jpeg", Encode(static (image, output) =>
            image.SaveAsJpeg(output)), token));
        // An archive entry's decoded stream may not seek; it is read into memory first.
        using var forward = ForwardOnly(Encode(static (image, output) => image.SaveAsGif(output)));
        Assert.False(forward.CanSeek);
        Assert.Equal(new FilesFileFacts(true, 0), FilesFileProbe.Read(forward, "splash.gif", token));
        Assert.Equal(default(FilesFileFacts), Probe("title.tga", new byte[18], token));
    }

    /// <summary>
    ///     Bytes of another format, a Neversoft variant or a truncated header are not regular, so the file converts;
    ///     the probe does not throw for them.
    /// </summary>
    [Fact]
    public void TheProbeRefusesMismatchedOrBrokenBytes()
    {
        var token = TestContext.Current.CancellationToken;
        var bmp = Encode(static (image, output) => image.SaveAsBmp(output));
        Assert.False(Probe("logo.png", bmp, token).IsRegular);
        Assert.False(Probe("sky.bmp", new byte[64], token).IsRegular);
        var png = Encode(static (image, output) => image.SaveAsPng(output));
        Assert.False(Probe("logo.png", png[..10], token).IsRegular);
        Assert.False(Probe("empty.gif", [], token).IsRegular);
    }

    /// <summary>
    ///     A TIFF's images are counted from its chain: a three-level mip chain is not regular; a single image is, and
    ///     a file that is no TIFF has no levels.
    /// </summary>
    [Fact]
    public void TheProbeCountsTiffLevels()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(new FilesFileFacts(false, 3), Probe("bake.tif", Tiff((4, 4), (2, 2), (1, 1)), token));
        Assert.Equal(new FilesFileFacts(true, 1),
            Probe("single.tiff", Encode(static (image, output) => image.SaveAsTiff(output)), token));
        Assert.Equal(new FilesFileFacts(false, 0), Probe("broken.tif", new byte[16], token));
    }

    /// <summary>A file of the made-up source listed at the top.</summary>
    /// <param name="name">The file's name.</param>
    /// <param name="media">What its name claims.</param>
    /// <param name="kind">Its kind.</param>
    /// <param name="parent">The level it lies in, or a new root.</param>
    /// <returns>The node, not yet adopted.</returns>
    private static BrowseNode Node(string name, BrowseMedia media, BrowseNodeKind kind = BrowseNodeKind.File,
        BrowseNode? parent = null)
    {
        parent ??= new BrowseNode("Root", string.Empty, BrowseClassification.Folder, null, null,
            new SourceRootOrigin("test:"));
        return new BrowseNode(name, name, new BrowseClassification(kind, media, kind == BrowseNodeKind.Archive), 1,
            parent, Of(name));
    }

    /// <summary>The kinds of a made-up file.</summary>
    /// <param name="name">The file's name.</param>
    /// <param name="media">What its name claims.</param>
    /// <param name="kind">Its kind.</param>
    /// <returns>The kinds.</returns>
    private static FilesExtractionKinds Kinds(string name, BrowseMedia media,
        BrowseNodeKind kind = BrowseNodeKind.File) => FilesExtractionRules.KindsOf(Node(name, media, kind));

    /// <summary>A listed entry of the made-up source.</summary>
    /// <param name="path">The entry's path.</param>
    /// <returns>The entry's origin.</returns>
    private static SourceEntryOrigin Of(string path) => new(new AssetReference("test:", path), null);

    /// <summary>Probes bytes from a seekable stream.</summary>
    /// <param name="name">The file's name.</param>
    /// <param name="bytes">Its bytes.</param>
    /// <param name="token">The test token.</param>
    /// <returns>The facts.</returns>
    private static FilesFileFacts Probe(string name, byte[] bytes, CancellationToken token)
    {
        using var input = new MemoryStream(bytes, writable: false);
        return FilesFileProbe.Read(input, name, token);
    }

    /// <summary>Encodes a 2 x 2 picture with ImageSharp.</summary>
    /// <param name="save">Saves the picture in one format.</param>
    /// <returns>The encoded bytes.</returns>
    private static byte[] Encode(Action<Image<Rgba32>, Stream> save)
    {
        using var image = new Image<Rgba32>(2, 2, new Rgba32(10, 20, 30, 255));
        using var output = new MemoryStream();
        save(image, output);
        return output.ToArray();
    }

    /// <summary>A readable stream over bytes that cannot seek, as an archive entry's decoded stream may be.</summary>
    /// <param name="bytes">The bytes it reads.</param>
    /// <returns>A deflate stream over the bytes, compressed in memory.</returns>
    private static DeflateStream ForwardOnly(byte[] bytes)
    {
        using var compressed = new MemoryStream();
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            deflate.Write(bytes);
        }

        return new DeflateStream(new MemoryStream(compressed.ToArray(), writable: false), CompressionMode.Decompress);
    }

    /// <summary>
    ///     Authors an uncompressed 8-bit grey TIFF with one image per page, chained as the Proving Ground mip chains
    ///     are (the layout of TiffMipChainTests' fixture).
    /// </summary>
    /// <param name="pages">Each page's width and height, outermost first.</param>
    /// <returns>The little-endian TIFF.</returns>
    private static byte[] Tiff(params (ushort Width, ushort Height)[] pages)
    {
        const int IfdSize = 2 + (9 * 12) + 4;
        var pixels = 8 + (pages.Length * IfdSize);
        var bytes = new byte[pixels + pages.Sum(static page => page.Width * page.Height)];
        bytes[0] = bytes[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 8);
        ushort[] tags = [256, 257, 258, 259, 262, 273, 277, 278, 279];
        for (var page = 0; page < pages.Length; page++)
        {
            var offset = 8 + (page * IfdSize);
            var (width, height) = pages[page];
            uint[] values = [width, height, 8, 1, 1, (uint)pixels, 1, height, (uint)(width * height)];
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), (ushort)tags.Length);
            for (var index = 0; index < tags.Length; index++)
            {
                var field = bytes.AsSpan(offset + 2 + (index * 12), 12);
                var isOffset = tags[index] == 273;
                BinaryPrimitives.WriteUInt16LittleEndian(field, tags[index]);
                BinaryPrimitives.WriteUInt16LittleEndian(field[2..], isOffset ? (ushort)4 : (ushort)3);
                BinaryPrimitives.WriteUInt32LittleEndian(field[4..], 1);
                if (isOffset)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(field[8..], values[index]);
                }
                else
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(field[8..], (ushort)values[index]);
                }
            }

            var next = page + 1 < pages.Length ? (uint)(offset + IfdSize) : 0u;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 2 + (9 * 12)), next);
            pixels += width * height;
        }

        return bytes;
    }
}
