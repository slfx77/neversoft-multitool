// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;
using NeversoftMultitool.Core.Formats.Saves;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>The ready-made parks on the discs of Underground and Underground 2, built from their editors.</summary>
public sealed class ThugParkLayoutTests(TestPaths paths)
{
    private const string Underground = "Tony Hawk's Underground (2003-10-2, PS2 - Final)";
    private const string Underground2 = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";
    private const string Wasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";

    /// <summary>
    ///     Every piece of every park is in its editor, and the floor stands exactly as high as the map says. Counts alone
    ///     would not show a floor one step too low. In Underground a piece can fill a cell, which then has no floor.
    /// </summary>
    [Theory]
    [InlineData(Underground, "SKATE5", 9, 1451, 11705, 508, 128, 50)]
    [InlineData(Underground2, "DATAP", 25, 4380, 18492, 1320, 251, 0)]
    [InlineData(Wasteland, "DATAP", 9, 1687, 7901, 532, 105, 0)]
    public void EveryParkStandsOnItsOwnFloor(string build, string folder, int parks, int pieces, int floor, int fences,
        int hidden, int filled)
    {
        var (kit, data) = Load(build, folder);
        var boxes = Ps2GeomObjectBoxes.Read(ThugParkSource.Find(data)!.ReadPieceScene());

        var layouts = kit.Parks.Select(entry => TryRead(kit, entry.Path)).OfType<ThugPark>()
            .Select(park => (park.Map, Layout: kit.Lay(park))).ToArray();

        var bare = 0;
        foreach (var (map, layout) in layouts)
        {
            Assert.Equal(0, layout.Unresolved);
            var tops = TopsByCell(map, layout, boxes);
            for (var x = map.X; x < map.X + map.Width; x++)
            {
                for (var z = map.Z; z < map.Z + map.Length; z++)
                {
                    if (!tops.TryGetValue((x, z), out var top))
                    {
                        bare++;
                        continue;
                    }

                    Assert.Equal(map.FloorHeight(x, z) * ThugParkPieces.StepHeight, MathF.Round(top));
                }
            }
        }

        Assert.Equal((parks, pieces, floor, fences, hidden, filled), (layouts.Length, Count(ThugParkPartKind.Piece),
            Count(ThugParkPartKind.Floor), Count(ThugParkPartKind.Fence), layouts.Sum(entry => entry.Layout.HiddenInPlay), bare));
        return;

        int Count(ThugParkPartKind kind) => layouts.Sum(entry => entry.Layout.Count(kind));
    }

    /// <summary>One whole park of each game: its rails, its posts, and the triangles of park, sky and surroundings.</summary>
    [Theory]
    [InlineData(Underground, "SKATE5", 1, 34, 50, 26548, 68, 4159)]
    [InlineData(Underground2, "DATAP", 1, 12, 15, 12042, 44, 1532)]
    [InlineData(Wasteland, "DATAP", 7, 33, 56, 26156, 44, 1710)]
    public void AParkIsBuiltWithItsRailsSkyAndSurroundings(string build, string folder, int number, int rails, int posts,
        int park, int sky, int surroundings)
    {
        var (kit, _) = Load(build, folder);

        var model = kit.Compose(kit.Read(kit.Parks.First(entry => entry.Number == number).Path), "park",
            TestContext.Current.CancellationToken);

        Assert.Equal((rails, posts, park, sky, surroundings),
            (model.Rails, model.Posts, Triangles("level__"), Triangles("sky__"), Triangles("shell__")));
        Assert.All(model.Document.Materials, material => Assert.InRange(material.TextureIndex ?? 0, 0, model.Document.Textures.Count - 1));
        return;

        int Triangles(string prefix) => model.Document.Meshes
            .Where(mesh => mesh.Name.StartsWith(prefix, StringComparison.Ordinal))
            .Sum(mesh => mesh.Primitives.Sum(primitive => primitive.Indices.Length / 3));
    }

    /// <summary>
    ///     A ramp's arrows add a blue chevron picture under a one-colour yellow tint. The tint goes into the picture, so the
    ///     blue fill, which adds nothing in the game, is black there and the vertices are white.
    /// </summary>
    [Fact]
    public void AnAddingTintIsInItsPicture()
    {
        var (kit, _) = Load(Underground2, "DATAP");
        var model = kit.Compose(kit.Read(kit.Parks.First(entry => entry.Number == 5).Path), "park",
            TestContext.Current.CancellationToken);
        var document = model.Document;

        var tinted = Enumerable.Range(0, document.Materials.Count).Where(index =>
            document.Materials[index].TextureIndex is { } texture &&
            document.Textures[texture].Name.Contains("tex_A054956C", StringComparison.Ordinal) &&
            document.Textures[texture].Name.Contains("tint", StringComparison.Ordinal)).ToArray();

        Assert.NotEmpty(tinted);
        var corners = document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Where(primitive => tinted.Contains(primitive.MaterialIndex)).SelectMany(static primitive => primitive.Vertices).ToArray();
        Assert.NotEmpty(corners);
        Assert.All(corners, static vertex => Assert.Equal((1f, 1f, 1f), (vertex.Color.X, vertex.Color.Y, vertex.Color.Z)));
        var pixels = Rgba(document.Textures[document.Materials[tinted[0]].TextureIndex!.Value].PngBytes!);
        Assert.Contains(pixels, static pixel => pixel is { R: 0, G: 0, B: 0, A: > 0 });
        Assert.DoesNotContain(pixels, static pixel => pixel is { B: > 0, A: > 0 });
    }

    private static Rgba32[] Rgba(byte[] png)
    {
        using var image = Image.Load<Rgba32>(png);
        var pixels = new Rgba32[image.Width * image.Height];
        image.CopyPixelDataTo(pixels);
        return pixels;
    }

    private (ThugParkKit Kit, string Data) Load(string build, string folder)
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), folder);
        Assert.SkipUnless(Directory.Exists(data), $"{build} is unavailable.");
        var kit = ThugParkKit.TryLoad(data, TestContext.Current.CancellationToken);
        Assert.NotNull(kit);
        return (kit, data);
    }

    private static ThugPark? TryRead(ThugParkKit kit, string path)
    {
        try
        {
            return kit.Read(path);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static Dictionary<(int X, int Z), float> TopsByCell(ThugParkMap map, ThugParkLayout layout,
        IReadOnlyDictionary<uint, Ps2GeomObjectBox> boxes)
    {
        var tops = new Dictionary<(int, int), float>();
        foreach (var part in layout.Parts.Where(part => part.Kind == ThugParkPartKind.Floor))
        {
            var cell = (Cell(part.Position.X), Cell(part.Position.Z));
            var box = boxes[part.SceneObject];
            var top = part.Position.Y + box.Centre.Y + box.HalfExtents.Y;
            tops[cell] = Math.Max(tops.GetValueOrDefault(cell, float.MinValue), top);
        }

        return tops;

        int Cell(float place) => (int)MathF.Floor(place / ThugParkPieces.CellSize) + map.FloorSide / 2;
    }
}
