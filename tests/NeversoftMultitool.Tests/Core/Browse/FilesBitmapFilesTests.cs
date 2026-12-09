// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Rle;
using NeversoftMultitool.Core.Formats.Texture;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     N3b: the bitmap files Explore &gt; Assets converts, and the output names they get, which must be the names the
///     Bitmaps view's scan and planner gave the same files, except that a BMP no longer takes a name (N3c); and the GIF
///     route of the owner's ruling of 2026-12-08.
/// </summary>
public sealed class FilesBitmapFilesTests
{
    /// <summary>
    ///     The app's texture name rule (TextureMemberProvider.NameRule, which this build does not compile) for the
    ///     names the texture reader takes: PNG and BMP, and not GIF, which Files leaves to the bitmap decoder.
    /// </summary>
    private static readonly BrowseClassifier Classifier = new([
        static name => StandardImageFile.IsCandidateFileName(name) && !FilesThumbnailLanes.IsBitmapFirst(name)
            ? BrowseMedia.Texture
            : BrowseMedia.None
    ]);

    /// <summary>The first frame of <see cref="Gif" />: red, then blue.</summary>
    private static readonly byte[] RedThenBlue = [255, 0, 0, 255, 0, 0, 255, 255];

    /// <summary>The second frame of an animated <see cref="Gif" />.</summary>
    private static readonly byte[] AllBlue = [0, 0, 255, 255, 0, 0, 255, 255];

    /// <summary>A file only the bitmap rules claim is a bitmap file; PNG and BMP go with the textures.</summary>
    [Fact]
    public async Task OnlyFilesNoTextureRuleClaimsAreBitmapFiles()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(Pictures);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        Assert.True(FilesBitmapFiles.IsBitmapFile(tree.Find("Rle/title.rle")!));
        Assert.True(FilesBitmapFiles.IsBitmapFile(tree.Find("Art/title.tga")!));
        Assert.True(FilesBitmapFiles.IsBitmapFile(tree.Find("Art/sky.tif")!));
        Assert.False(FilesBitmapFiles.IsBitmapFile(tree.Find("Rle/title.png")!));
        Assert.False(FilesBitmapFiles.IsBitmapFile(tree.Find("Art/logo.bmp")!));
        Assert.False(FilesBitmapFiles.IsBitmapFile(tree.Find("readme.txt")!));
        Assert.False(FilesBitmapFiles.IsBitmapFile(tree.Find("Rle")!));
        Assert.False(FilesBitmapFiles.IsBitmapFile(tree.Root));
    }

    /// <summary>
    ///     The outputs of a folder are named by the Bitmaps view's planner over every planned name of the folder (BMPs
    ///     left out), so an unconverted PNG still keeps its stem and same-stem outputs still go into mirrored folders;
    ///     the width is the row's as Extract captured it, typed or detected, and a format with its own dimensions gets
    ///     none.
    /// </summary>
    [Fact]
    public async Task FolderOutputsAreNamedAsTheBitmapsViewNamedThem()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(Pictures);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        var output = Path.Combine(folder.Root, "out");
        var rle = tree.Find("Rle/title.rle")!;
        var tga = tree.Find("Art/title.tga")!;
        var rows = new FilesBitmapRows();
        var export = FilesBitmapExport.Capture(rows, tree, [rle, tga], output)!;
        Assert.Equal([rle, tga], export.Files);
        var requests = export.CreateRequests(token);

        // The Bitmaps view's scan, BMPs left out: every planned file under the folder, planned from the folder.
        var scanned = Directory.EnumerateFiles(folder.Root, "*", SearchOption.AllDirectories)
            .Where(FilesBitmapFiles.IsPlannedName).ToArray();
        var plans = BitmapOutputPathPlanner.Plan(scanned, folder.Root);
        string Expected(string relative) =>
            Path.Combine(output, plans[Array.IndexOf(scanned, folder.PathOf(relative))].RelativePngPath);
        Assert.Equal([Expected("Rle/title.rle"), Expected("Art/title.tga")],
            requests.Select(static request => request.OutputPath));
        Assert.All(requests, static request => Assert.EndsWith("title_converted.png", request.OutputPath));
        Assert.NotEqual(requests[0].OutputPath, requests[1].OutputPath);

        var detected = rows.Find(rle)!.DetectedWidth(token);
        Assert.Equal((int?)detected, requests[0].Width);
        Assert.Null(requests[1].Width);

        // A width typed after Extract was pressed belongs to the next Extract, as in the Bitmaps view. 333 is not a
        // width the detection tries, so it cannot be the detected one.
        rows.Find(rle)!.WidthOverride = 333;
        Assert.Equal((int?)detected, export.CreateRequests(token)[0].Width);
        var next = FilesBitmapExport.Capture(rows, tree, [rle, tga], output)!;
        Assert.Equal((int?)333, next.CreateRequests(token)[0].Width);
    }

    /// <summary>
    ///     An archive's duplicate nested entries keep separate outputs, named as the Bitmaps view named them (entries
    ///     of one path in table order), and each output is converted from its own entry.
    /// </summary>
    [Fact]
    public async Task DuplicateNestedBitmapsConvertFromTheirOwnEntries()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("ignored.txt", [1]), ("direct.tga", Tga(10)),
            ("packs/same.pre", Pre(("images/same.tga", Tga(21)), ("images/same.tga", Tga(22)))),
            ("packs/same.pre", Pre(("images/same.tga", Tga(31)), ("images/same.tga", Tga(32)))));
        await using var folder = BrowseTestFolder.CreateFiles(("TEST.WAD", wad), ("TEST.HED", hed));
        var snapshot = await folder.OpenArchiveAsync("TEST.WAD", token);
        await using var tree = await BrowseTree.LoadArchiveAsync(snapshot, Classifier, token);
        await FilesTextureFiles.ListTextureArchivesAsync(tree, tree.Root, null, token);
        var files = BitmapFiles(tree.Root);
        Assert.Equal(5, files.Count);
        var output = Path.Combine(folder.Root, "converted");
        var requests = FilesBitmapExport.Capture(new FilesBitmapRows(), tree, files, output)!.CreateRequests(token);

        // The Bitmaps view planned these names in this order: the root entry, then the nested ones in table order.
        string[] scanned =
        [
            "TEST.WAD::direct.tga", "TEST.WAD::packs/same.pre::images/same.tga",
            "TEST.WAD::packs/same.pre::images/same.tga", "TEST.WAD::packs/same.pre::images/same.tga",
            "TEST.WAD::packs/same.pre::images/same.tga"
        ];
        var plans = BitmapOutputPathPlanner.Plan(scanned, folder.Root);
        byte[] reds = [10, 21, 22, 31, 32];
        Dictionary<byte, string> expected = [];
        for (var index = 0; index < reds.Length; index++)
        {
            expected[reds[index]] = Path.Combine(output, plans[index].RelativePngPath);
        }

        Assert.Equal(5, requests.Select(static request => request.OutputPath)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count());
        List<byte> converted = [];
        foreach (var request in requests)
        {
            var result = BitmapConversion.Execute(request.Source, request.Width, request.OutputPath, token);
            Assert.True(result.Decoded.Success, result.Decoded.ErrorMessage);
            Assert.Equal(1, result.LevelsWritten);
            using var image = await Image.LoadAsync<Rgba32>(request.OutputPath, token);
            Assert.Equal((byte)41, image[0, 0].A);
            Assert.Equal(expected[image[0, 0].R], request.OutputPath);
            converted.Add(image[0, 0].R);
        }

        Assert.Equal(reds, converted.Order().ToArray());
    }

    /// <summary>
    ///     An archive entered inside an opened folder, which the Bitmaps view never read, joins the name set named
    ///     after the folder holding the archive, so its output and a loose file's output of the same stem go into
    ///     folders that mirror their sources.
    /// </summary>
    [Fact]
    public async Task ArchiveInAFolderIsNamedFromTheArchivesFolder()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("title.tga", Tga(7)));
        byte[] rleBytes = [.. Enumerable.Range(0, 64).Select(static value => (byte)value)];
        await using var folder = BrowseTestFolder.CreateFiles(("Rle/title.rle", rleBytes), ("CD/CD.WAD", wad),
            ("CD/CD.HED", hed));
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        await tree.EnterArchiveAsync(tree.Find("CD/CD.WAD")!, null, token);
        var rle = tree.Find("Rle/title.rle")!;
        var entry = tree.Find("CD/CD.WAD/title.tga")!;
        Assert.True(FilesBitmapFiles.IsBitmapFile(entry));
        var output = Path.Combine(folder.Root, "out");
        var requests = FilesBitmapExport.Capture(new FilesBitmapRows(), tree, [rle, entry], output)!
            .CreateRequests(token);

        // The set: the loose file by its full path, the entry as "archive::entry" under the archive's folder.
        string[] names = [folder.PathOf("Rle/title.rle"), Path.Join(folder.PathOf("CD"), "CD.WAD::title.tga")];
        var plans = BitmapOutputPathPlanner.Plan(names, folder.Root);
        Assert.Equal([Path.Combine(output, plans[0].RelativePngPath), Path.Combine(output, plans[1].RelativePngPath)],
            requests.Select(static request => request.OutputPath));
        Assert.Equal(2, requests.Select(static request => request.OutputPath)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(requests, static request => Assert.Equal("title.png", Path.GetFileName(request.OutputPath)));
        Assert.Null(requests[1].Width);
    }

    /// <summary>
    ///     A BMP leaves the planned names: Files converts it with the textures as "name.bmp.png", so no bitmap output
    ///     can take its name. Every other name the bitmap rules claim stays, PNGs included, whose stems stay reserved.
    /// </summary>
    [Fact]
    public void ABmpLeavesThePlannedNames()
    {
        Assert.False(FilesBitmapFiles.IsPlannedName("title_h.bmp"));
        Assert.False(FilesBitmapFiles.IsPlannedName("CD.WAD::LOGO.BMP"));
        Assert.False(FilesBitmapFiles.IsPlannedName("readme.txt"));
        foreach (var name in new[]
                 {
                     "logo.png", "splash.gif", "bake.tif", "title_h.zlb", "legal.rle", "title.tga", "photo.jpg"
                 })
        {
            Assert.True(FilesBitmapFiles.IsPlannedName(name), name);
        }
    }

    /// <summary>
    ///     THPS1's CD.WAD lists title_h.bmp beside title_h.zlb. The BMP no longer reserves the stem, so the ZLB's
    ///     output is title_h.png, not the title_h_2.png the host run wrote.
    /// </summary>
    [Fact]
    public async Task AWadBmpNoLongerTakesTheStemOfItsZlb()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("title_h.bmp", [0x42, 0x4D, 0, 0]), ("title_h.zlb", [1, 2, 3, 4]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        await tree.EnterArchiveAsync(tree.Find("CD.WAD")!, null, token);
        var zlb = tree.Find("CD.WAD/title_h.zlb")!;
        Assert.True(FilesBitmapFiles.IsBitmapFile(zlb));
        Assert.False(FilesBitmapFiles.IsBitmapFile(tree.Find("CD.WAD/title_h.bmp")!));
        var rows = new FilesBitmapRows();
        rows.Get(zlb, tree)!.WidthOverride = 2;
        var output = Path.Combine(folder.Root, "out");
        var request = Assert.Single(FilesBitmapExport.Capture(rows, tree, [zlb], output)!.CreateRequests(token));
        Assert.Equal(Path.Combine(output, "title_h.png"), request.OutputPath);
    }

    /// <summary>
    ///     With a loose CD/title_h.zlb beside it, as on the disc, the two ZLBs of one stem go into folders that mirror
    ///     their sources, each title_h.png, with no "_2".
    /// </summary>
    [Fact]
    public async Task TwoZlbsOfOneStemMirrorTheirFoldersWithoutASuffix()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("title_h.bmp", [0x42, 0x4D, 0, 0]), ("title_h.zlb", [1, 2, 3, 4]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed),
            ("CD/title_h.zlb", [5, 6, 7, 8]), ("CD/title_h.bmp", [0x42, 0x4D, 0, 0]));
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        await tree.EnterArchiveAsync(tree.Find("CD.WAD")!, null, token);
        BrowseNode[] files = [tree.Find("CD.WAD/title_h.zlb")!, tree.Find("CD/title_h.zlb")!];
        var rows = new FilesBitmapRows();
        foreach (var file in files)
        {
            rows.Get(file, tree)!.WidthOverride = 2;
        }

        var output = Path.Combine(folder.Root, "out");
        var requests = FilesBitmapExport.Capture(rows, tree, files, output)!.CreateRequests(token);
        string[] names = [Path.Join(folder.Root, "CD.WAD::title_h.zlb"), folder.PathOf("CD/title_h.zlb")];
        var plans = BitmapOutputPathPlanner.Plan(names, folder.Root);
        Assert.Equal([Path.Combine(output, plans[0].RelativePngPath), Path.Combine(output, plans[1].RelativePngPath)],
            requests.Select(static request => request.OutputPath));
        Assert.Equal([Path.Combine(output, "CD.WAD", "title_h.png"), Path.Combine(output, "CD", "title_h.png")],
            requests.Select(static request => request.OutputPath));
    }

    /// <summary>
    ///     A static GIF goes to the bitmap side: bitmap media only, so the tile and the preview decode it as
    ///     FilesPictureProducer and FilesBitmapPreview do, with no width row; the texture export leaves it out; and
    ///     Extract converts it to "&lt;stem&gt;.png", the Bitmaps view's name, not the texture export's
    ///     "&lt;name&gt;.gif.png". PNG and BMP stay with the textures.
    /// </summary>
    [Fact]
    public async Task AStaticGifPreviewsAndExtractsThroughTheBitmapDecoder()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.True(FilesThumbnailLanes.IsBitmapFirst("Art/Splash.GIF"));
        Assert.False(FilesThumbnailLanes.IsBitmapFirst("logo.png"));
        Assert.False(FilesThumbnailLanes.IsBitmapFirst("sky.bmp"));
        Assert.Equal(BrowseMedia.Bitmap, Classifier.Classify("splash.gif").Media);
        Assert.Equal(BrowseMedia.Texture | BrowseMedia.Bitmap, Classifier.Classify("logo.png").Media);
        Assert.Equal(BrowseMedia.Texture | BrowseMedia.Bitmap, Classifier.Classify("sky.bmp").Media);
        await using var folder = BrowseTestFolder.CreateFiles(("Art/splash.gif", Gif(animated: false)));
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        var gif = tree.Find("Art/splash.gif")!;
        Assert.False(FilesThumbnailLanes.IsTexture(gif.Media));
        Assert.False(FilesTextureFiles.IsTextureFile(gif));
        Assert.True(FilesBitmapFiles.IsBitmapFile(gif));

        var rows = new FilesBitmapRows();
        var row = rows.Get(gif, tree)!;
        Assert.True(row.HasSelfDescribedDimensions);
        var preview = BitmapPreviewLoader.Decode(row.Source, row.FileName, row.EffectiveWidth(token), token);
        Assert.True(preview.Result.Success, preview.Result.ErrorMessage);
        var image = preview.Image;
        Assert.NotNull(image);
        Assert.Equal((2, 1), (image.Width, image.Height));
        Assert.Equal(RedThenBlue, image.Pixels.ToArray());

        var output = Path.Combine(folder.Root, "out");
        var request = Assert.Single(FilesBitmapExport.Capture(rows, tree, [gif], output)!.CreateRequests(token));
        Assert.Equal(Path.Combine(output, "splash.png"), request.OutputPath);
        Assert.Null(request.Width);
        await AssertConvertedAsync(request, RedThenBlue, token);
    }

    /// <summary>
    ///     An animated GIF, which the texture reader refuses, offers its frames in the preview, as the Bitmaps view did
    ///     (FilesBitmapPreview decodes a chosen frame with BitmapGifPreview), and Extract converts its first frame.
    /// </summary>
    [Fact]
    public async Task AnAnimatedGifOffersItsFramesAndConvertsItsFirstFrame()
    {
        var token = TestContext.Current.CancellationToken;
        var bytes = Gif(animated: true);
        Assert.False(StandardImageFile.Parse(bytes).Success);
        await using var folder = BrowseTestFolder.CreateFiles(("anim.gif", bytes));
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        var gif = tree.Find("anim.gif")!;
        Assert.True(FilesBitmapFiles.IsBitmapFile(gif));

        var rows = new FilesBitmapRows();
        var row = rows.Get(gif, tree)!;
        var preview = BitmapPreviewLoader.Decode(row.Source, row.FileName, row.EffectiveWidth(token), token);
        Assert.Equal((int?)2, preview.Frames?.FrameCount);
        var first = preview.Image;
        Assert.NotNull(first);
        Assert.Equal(RedThenBlue, first.Pixels.ToArray());
        var second = BitmapGifPreview.DecodeFrame(row.Source, 1, BitmapGifPreview.DefaultPolicy, token);
        Assert.Equal(AllBlue, second.Pixels.ToArray());

        var output = Path.Combine(folder.Root, "out");
        var request = Assert.Single(FilesBitmapExport.Capture(rows, tree, [gif], output)!.CreateRequests(token));
        Assert.Equal(Path.Combine(output, "anim.png"), request.OutputPath);
        await AssertConvertedAsync(request, RedThenBlue, token);
    }

    /// <summary>Pictures: an RLE and a PNG of one stem, a TGA of that stem elsewhere, a BMP, a TIFF.</summary>
    private static (string Path, int Length)[] Pictures =>
    [
        ("Rle/title.rle", 64), ("Rle/title.png", 8), ("Art/title.tga", 8), ("Art/logo.bmp", 8), ("Art/sky.tif", 8),
        ("readme.txt", 4)
    ];

    /// <summary>Every bitmap file under a node, in tree order.</summary>
    /// <param name="node">The node to walk.</param>
    /// <returns>The files.</returns>
    private static List<BrowseNode> BitmapFiles(BrowseNode node)
    {
        List<BrowseNode> files = [];
        foreach (var child in node.Children)
        {
            if (FilesBitmapFiles.IsBitmapFile(child))
            {
                files.Add(child);
            }

            files.AddRange(BitmapFiles(child));
        }

        return files;
    }

    /// <summary>Authors a one-pixel, top-origin TGA whose exact red and alpha values distinguish occurrences.</summary>
    /// <param name="red">The distinguishing red component.</param>
    /// <returns>An uncompressed 32-bit TGA.</returns>
    private static byte[] Tga(byte red)
    {
        var bytes = new byte[22];
        bytes[2] = 2;
        bytes[12] = 1;
        bytes[14] = 1;
        bytes[16] = 32;
        bytes[17] = 0x28;
        bytes[18] = 3;
        bytes[19] = 2;
        bytes[20] = red;
        bytes[21] = 41;
        return bytes;
    }

    /// <summary>Authors a 2 x 1 GIF whose first frame is red, then blue; an animated one adds a blue frame.</summary>
    /// <param name="animated">Whether to add the second frame.</param>
    /// <returns>The encoded GIF.</returns>
    private static byte[] Gif(bool animated)
    {
        using var image = new Image<Rgba32>(2, 1, new Rgba32(255, 0, 0, 255));
        image[1, 0] = new Rgba32(0, 0, 255, 255);
        if (animated)
        {
            using var next = new Image<Rgba32>(2, 1, new Rgba32(0, 0, 255, 255));
            image.Frames.AddFrame(next.Frames.RootFrame);
        }

        using var encoded = new MemoryStream();
        image.SaveAsGif(encoded);
        return encoded.ToArray();
    }

    /// <summary>Converts one request as the Extraction page's operation does and checks the PNG it wrote.</summary>
    /// <param name="request">The planned conversion.</param>
    /// <param name="expected">The expected 2 x 1 RGBA pixels.</param>
    /// <param name="token">The test token.</param>
    /// <returns>Completion.</returns>
    private static async Task AssertConvertedAsync(BitmapConversionRequest request, byte[] expected,
        CancellationToken token)
    {
        var result = BitmapConversion.Execute(request.Source, request.Width, request.OutputPath, token);
        Assert.True(result.Decoded.Success, result.Decoded.ErrorMessage);
        Assert.Equal(1, result.LevelsWritten);
        using var image = await Image.LoadAsync<Rgba32>(request.OutputPath, token);
        Assert.Equal((2, 1), (image.Width, image.Height));
        var pixels = new byte[expected.Length];
        image.CopyPixelDataTo(pixels);
        Assert.Equal(expected, pixels);
    }

    /// <summary>Authors stored PRE-v3 members in their table order.</summary>
    /// <param name="entries">Member paths and bytes, duplicate names included.</param>
    /// <returns>A small PRE archive.</returns>
    internal static byte[] Pre(params (string Name, byte[] Bytes)[] entries)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(0);
        writer.Write(0xABCD0003u);
        writer.Write(entries.Length);
        foreach (var (name, bytes) in entries)
        {
            var nameBytes = Encoding.ASCII.GetBytes(name + "\0");
            writer.Write(bytes.Length);
            writer.Write(0);
            writer.Write(checked((short)nameBytes.Length));
            writer.Write((short)0);
            writer.Write(0u);
            writer.Write(nameBytes);
            writer.Write(bytes);
            writer.Write(new byte[(4 - bytes.Length % 4) % 4]);
        }

        var result = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result, result.Length);
        return result;
    }
}
