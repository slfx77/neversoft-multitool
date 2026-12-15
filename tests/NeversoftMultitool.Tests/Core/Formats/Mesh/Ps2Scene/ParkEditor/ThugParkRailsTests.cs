// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;
using NeversoftMultitool.Core.Formats.Saves;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>The rails and posts a player draws, and the way a part of a park is turned, on models made here.</summary>
public sealed class ThugParkRailsTests
{
    private const int Apex = 0;

    // The order the PS2 model has its corners in, written out again from the game's source.
    private static readonly int[] Starts = [2, 19, 0, 4, 11, 17, 21, 1, 3, 13, 15];
    private static readonly int[] Ends = [7, 18, 9, 5, 10, 16, 20, 8, 6, 12, 14];
    private static readonly int[] PostBottoms = [1, 3, 5, 7, 9, 10, 11, 12, 13];

    /// <summary>A straight piece runs from point to point with its top on them and its foot a rail's height below.</summary>
    [Theory]
    [InlineData(100, 0)]
    [InlineData(0, 100)]
    [InlineData(-60, 80)]
    public void ARailRunsFromPointToPoint(float x, float z)
    {
        var start = new Vector3(10, 50, 20);
        var end = start + new Vector3(x, 0, z);

        var rail = Assert.Single(ThugParkRails.Rails([Point(start), Point(end)], RailModel()));

        AssertNear(start, rail[Starts[Apex]]);
        AssertNear(end, rail[Ends[Apex]]);
        Assert.Equal(50 - ThugParkRails.RailHeight, rail.Min(static corner => corner.Y), 3);
        var along = Vector3.Normalize(end - start);
        Assert.All(Starts, corner => Assert.Equal(0, Vector3.Dot(rail[corner] - start, along), 3));
        Assert.All(Ends, corner => Assert.Equal(0, Vector3.Dot(rail[corner] - end, along), 3));
    }

    /// <summary>Two pieces share their corners at a bend, and do not where the rail turns back on itself.</summary>
    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(0, 10, false)]
    public void PiecesMeetAtABend(float x, float z, bool meet)
    {
        ThugParkRailPoint[] points = [Point(new Vector3(0, 50, 0)), Point(new Vector3(100, 50, 0)), Point(new Vector3(x, 50, z))];

        var rails = ThugParkRails.Rails(points, RailModel());

        Assert.Equal(2, rails.Count);
        var shared = Enumerable.Range(0, Starts.Length).Count(corner => rails[0][Ends[corner]] == rails[1][Starts[corner]]);
        Assert.Equal(meet, shared == Starts.Length);
        AssertNear(points[1].Position, rails[0][Ends[Apex]]);
        AssertNear(points[1].Position, rails[1][Starts[Apex]]);
    }

    /// <summary>A post reaches from under the rail to the ground. A point without one, or too near the ground, has none.</summary>
    [Fact]
    public void APostReachesTheGround()
    {
        ThugParkRailPoint[] points =
        [
            Point(new Vector3(0, 90, 0)), Point(new Vector3(100, 90, 0), false), Point(new Vector3(200, 32, 0)),
            Point(new Vector3(300, 70, 0))
        ];

        var posts = ThugParkRails.Posts(points, PostModel(), static (_, _) => 30).ToArray();

        Assert.Equal(2, posts.Length);
        Assert.Equal([(30f, 90 - ThugParkRails.RailHeight), (30f, 70 - ThugParkRails.RailHeight)],
            posts.Select(static post => (MathF.Round(post.Min(static corner => corner.Y), 3), post.Max(static corner => corner.Y))));
    }

    /// <summary>A model with other corners is refused, so a rail is never bent from the wrong ones.</summary>
    [Fact]
    public void OnlyTheEditorsOwnModelsAreBent()
    {
        Assert.True(ThugParkRails.IsRailModel(RailModel()));
        Assert.True(ThugParkRails.IsPostModel(PostModel()));
        var swapped = RailModel();
        (swapped[0], swapped[1]) = (swapped[1], swapped[0]);
        Assert.False(ThugParkRails.IsRailModel(swapped));
        Assert.False(ThugParkRails.IsRailModel(PostModel()));
        Assert.False(ThugParkRails.IsPostModel([.. PostModel().Select(static corner => corner + Vector3.UnitY)]));
    }

    /// <summary>One quarter turn takes the x axis to the negative z axis, and turning back undoes every turn.</summary>
    [Fact]
    public void APartIsTurnedInQuarters()
    {
        Assert.Equal(new Vector3(0, 5, -1), ThugParkPart.Turn(new Vector3(1, 5, 0), 1));
        Assert.Equal(new Vector3(-1, 5, 0), ThugParkPart.Turn(new Vector3(1, 5, 0), 2));
        Assert.Equal(new Vector3(0, 5, 1), ThugParkPart.Turn(new Vector3(1, 5, 0), 3));
        var point = new Vector3(3, 4, 5);
        for (var turn = 0; turn < 4; turn++)
        {
            var part = new ThugParkPart(1, new Vector3(120, 48, -240), turn, ThugParkPartKind.Piece);
            Assert.Equal(point, part.FromPark(part.ToPark(point)));
        }
    }

    /// <summary>The ground is the highest surface the game's line checks would meet, and height zero where there is none.</summary>
    [Fact]
    public void TheGroundIsTheHighestSurface()
    {
        var shape = new ColObject
        {
            Checksum = 7,
            Flags = 0,
            BBoxMin = new Vector3(-10, 0, -10),
            BBoxMax = new Vector3(10, 9, 10),
            Intensities = [],
            Vertices =
            [
                new Vector3(-10, 2, -10), new Vector3(10, 2, -10), new Vector3(-10, 2, 10),
                new Vector3(-10, 9, -10), new Vector3(10, 9, -10), new Vector3(-10, 9, 10)
            ],
            Faces = [new ColFace(0, 0, 0, 1, 2), new ColFace(0x10, 0, 3, 4, 5)]
        };
        var ground = new ThugParkGround([new ThugParkPart(7, new Vector3(100, 48, 0), 1, ThugParkPartKind.Piece)],
            new Dictionary<uint, ColObject> { [7] = shape });

        // Turned once, the object's corner at (-10, -10) stands at (-10, 10) from its middle.
        Assert.Equal(50, ground.HeightAt(95, 5));
        Assert.Equal(0, ground.HeightAt(105, -5));
        Assert.Equal(0, ground.HeightAt(0, 0));
    }

    private static ThugParkRailPoint Point(Vector3 position, bool hasPost = true) => new(position, hasPost);

    private static Vector3[] RailModel()
    {
        var model = new Vector3[22];
        for (var corner = 0; corner < Starts.Length; corner++)
        {
            var profile = new Vector3(0, -ThugParkRails.RailHeight * corner / (Starts.Length - 1), (corner & 1) - 0.5f);
            model[Starts[corner]] = profile with { X = -60, Z = corner == Apex ? 0 : profile.Z };
            model[Ends[corner]] = model[Starts[corner]] with { X = 60 };
        }

        return model;
    }

    private static Vector3[] PostModel()
    {
        var model = new Vector3[14];
        for (var corner = 0; corner < model.Length; corner++)
        {
            model[corner] = new Vector3(corner % 3 - 1, PostBottoms.Contains(corner) ? -4 : 4, corner % 2);
        }

        return model;
    }

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 0.001f, $"Expected {expected}, got {actual}.");
}
