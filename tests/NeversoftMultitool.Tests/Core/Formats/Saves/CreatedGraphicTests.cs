// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Saves;

/// <summary>Created graphics of Underground 2 and American Wasteland.</summary>
public sealed class CreatedGraphicTests(TestPaths paths)
{
    private const string Underground2 = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";
    private const string Wasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";

    [Fact]
    public void LayersComeFromTheBackToTheFrontWithoutTheUnusedOnes()
    {
        var graphic = CreatedGraphic.TryRead(Save(Layer(2, "grap_1", ""), Layer(0, "none", "Hi"), Layer(1, "none", "")));

        Assert.NotNull(graphic);
        Assert.Equal([0, 2], graphic.Layers.Select(layer => layer.Order));
        Assert.Equal(("Hi", 0u), (graphic.Layers[0].Text, graphic.Layers[0].Picture));
        Assert.Equal(("", SaveBuilder.Key("grap_1")), (graphic.Layers[1].Text, graphic.Layers[1].Picture));
        Assert.Equal(1.5f, graphic.Layers[1].Scale);
        Assert.Equal(45, graphic.Layers[1].Rotation);
    }

    [Fact]
    public void ASaveWithoutLayersHasNoGraphic() => Assert.Null(CreatedGraphic.TryRead([]));

    /// <summary>
    ///     The disc holds the finished picture of every ready-made graphic, drawn on a wall. Each drawing must be nearer to its
    ///     own picture than to any of the others. One is mostly see-through paper, so the wall behind it decides.
    /// </summary>
    [Fact]
    public void ReadyMadeGraphicsLookLikeTheirFinishedPictures()
    {
        var pieces = Pieces(Underground2, out var folder);
        var graphics = pieces.ReadReadyMade(TestContext.Current.CancellationToken);
        Assert.Equal(35, graphics.Count);

        var finished = Directory.GetFiles(Path.Combine(folder, "images", "cagr_premade"), "*.img.ps2").ToDictionary(
            file => Path.GetFileName(file).Split('.')[0].ToLowerInvariant(),
            file => Ps2TexFile.Parse(File.ReadAllBytes(file)).Textures[0].Pixels!);
        Assert.Equal(50, finished.Count);
        var nearest = graphics.Count(entry =>
        {
            var drawn = CreatedGraphicPainter.Draw(entry.Graphic, pieces, token: TestContext.Current.CancellationToken);
            return finished.MinBy(picture => Difference(drawn, picture.Value)).Key.Equals(entry.Name, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Equal(34, nearest);
    }

    /// <summary>
    ///     American Wasteland kept the list of Underground 2, and the finished pictures with it, but drew most of the pictures the
    ///     list names anew and left others out. So its ready-made graphics cannot look like their finished pictures.
    /// </summary>
    [Fact]
    public void AmericanWastelandKeptTheListOfUnderground2WithOtherPictures()
    {
        var older = Pieces(Underground2, out _);
        var newer = Pieces(Wasteland, out _);
        var graphics = newer.ReadReadyMade(TestContext.Current.CancellationToken);
        var before = older.ReadReadyMade(TestContext.Current.CancellationToken);
        Assert.Equal(before.Select(entry => entry.Name), graphics.Select(entry => entry.Name));
        Assert.All(before.Zip(graphics), pair => Assert.Equal(pair.First.Graphic.Layers, pair.Second.Graphic.Layers));

        var pictures = graphics.SelectMany(entry => entry.Graphic.Layers).Select(layer => layer.Picture).Where(picture => picture != 0)
            .Distinct().ToArray();
        var kept = pictures.Where(picture => newer.Picture(picture) is not null).ToArray();
        var same = kept.Count(picture => older.Picture(picture)!.Pixels.AsSpan().SequenceEqual(newer.Picture(picture)!.Pixels));
        Assert.Equal((108, 84, 9), (pictures.Length, kept.Length, same));
    }

    private CreatedGraphicPieces Pieces(string build, out string folder)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        folder = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), "DATAP");
        Assert.SkipWhen(!Directory.Exists(folder), "The game is not available");
        var pieces = CreatedGraphicPieces.Find(folder, TestContext.Current.CancellationToken);
        Assert.NotNull(pieces);
        return pieces;
    }

    private static double Difference(byte[] drawn, byte[] finished)
    {
        long sum = 0, count = 0;
        for (var pixel = 0; pixel < drawn.Length; pixel += 4)
        {
            if (drawn[pixel + 3] <= 230)
            {
                continue;
            }

            count += 3;
            for (var channel = 0; channel < 3; channel++)
            {
                sum += Math.Abs(drawn[pixel + channel] - finished[pixel + channel]);
            }
        }

        return (double)sum / count;
    }

    private static List<QbStructBuffer.Component> Save(params byte[][] layers) => QbStructBuffer.Parse(SaveBuilder.Struct(
        SaveBuilder.Field(12, CreatedGraphic.LayersField,
            [10, .. BitConverter.GetBytes((ushort)layers.Length), .. layers.SelectMany(static layer => layer)])));

    private static byte[] Layer(int order, string picture, string text) => SaveBuilder.Struct(
        SaveBuilder.Field(13, "texture_id", SaveBuilder.Word(SaveBuilder.Key(picture))),
        SaveBuilder.Field(3, "string", [.. System.Text.Encoding.Latin1.GetBytes(text), 0]),
        SaveBuilder.Field(1, "font_id", SaveBuilder.Word(1)),
        SaveBuilder.Field(1, "pos_x", SaveBuilder.Word(32)),
        SaveBuilder.Field(1, "pos_y", SaveBuilder.Word(30)),
        SaveBuilder.Field(1, "rot", SaveBuilder.Word(45)),
        SaveBuilder.Field(2, "scale", BitConverter.GetBytes(1.5f)),
        SaveBuilder.Field(1, "flip_h", SaveBuilder.Word(0)),
        SaveBuilder.Field(1, "flip_v", SaveBuilder.Word(1)),
        SaveBuilder.Field(12, "hsva", [1, 4, 0, .. SaveBuilder.Word(0), .. SaveBuilder.Word(90), .. SaveBuilder.Word(60), .. SaveBuilder.Word(128)]),
        SaveBuilder.Field(1, "layer_id", SaveBuilder.Word((uint)order)));
}
