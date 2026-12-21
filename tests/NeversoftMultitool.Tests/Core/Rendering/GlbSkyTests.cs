// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Rendering;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Rendering;

/// <summary>
///     A render draws the sky the way the viewer does: centred on the eye, behind everything, one layer over the other, and
///     an orthographic view, whose rays all point one way, sees the one colour straight ahead.
/// </summary>
public sealed class GlbSkyTests
{
    private static readonly Rgba32 Red = new(255, 0, 0, 255);
    private static readonly Rgba32 Blue = new(0, 0, 255, 255);

    // Far from the sky's own place in the file, looking along -Z.
    private static readonly ViewPose Camera = new(new Vector3(1000f, 0f, 0f), 0f, 0f, 60f, 32, 32);

    [Fact]
    public void RenderThroughPose_DrawsTheSkyAroundTheEyeBehindTheWorld()
    {
        using var image = GlbRenderer.RenderScene(Scene(World(), Quad(new(0f, 0f, -50f), 500f, 500f, Red, 0)), pose: Camera);

        AssertColour(Red, image[0, 0]);
        AssertColour(new Rgba32(0, 255, 0, 255), image[16, 16]);
    }

    [Fact]
    public void RenderThroughPose_LeavesTheSameQuadInItsPlaceWhenItIsNotSky()
    {
        using var image = GlbRenderer.RenderScene(Scene(World(), Quad(new(0f, 0f, -50f), 500f, 500f, Red)), pose: Camera);

        Assert.Equal(new Rgba32(0, 0, 0, 0), image[0, 0]);
    }

    [Fact]
    public void RenderThroughPose_PaintsEachLayerOverTheOnesBefore()
    {
        // The first layer is the nearer one, so depth must not decide between layers.
        var scene = Scene(World(), Quad(new(0f, 0f, -20f), 500f, 500f, Red, 0), Quad(new(0f, 0f, -50f), 500f, 500f, Blue, 1));

        using var image = GlbRenderer.RenderScene(scene, pose: Camera);

        AssertColour(Blue, image[0, 0]);
    }

    [Fact]
    public void RenderThroughPose_ClearsToTheBackdrop()
    {
        var scene = Scene(World());
        scene.SkyBackdrop = 0x0000FF;

        using var image = GlbRenderer.RenderScene(scene, pose: Camera);

        AssertColour(Blue, image[0, 0]);
    }

    [Fact]
    public void RenderScene_FillsAnOrthographicBackgroundWithTheSkyStraightAhead()
    {
        // The default view looks along -Z and a little down; a thin bar leaves the corners to the sky.
        var scene = Scene(Quad(Vector3.Zero, 0.1f, 1f, new Rgba32(0, 255, 0, 255)), Quad(new(0f, 0f, -50f), 500f, 500f, Red, 0));

        using var image = GlbRenderer.RenderScene(scene, fixedWidth: 32, fixedHeight: 32);

        AssertColour(Red, image[0, 0]);
        AssertColour(Red, image[31, 31]);
    }

    [Fact]
    public void RenderScene_DrawsAFileOfSkyAloneAsOrdinaryGeometry()
    {
        using var image = GlbRenderer.RenderScene(Scene(Quad(Vector3.Zero, 1f, 1f, Red, 0)), fixedWidth: 16, fixedHeight: 16);

        AssertColour(Red, image[8, 8]);
    }

    [Fact]
    public void LayerOf_FollowsTheViewersNamesAndMarks()
    {
        var model = ModelRoot.CreateModel();
        var root = model.UseScene(0);
        var named = root.CreateNode("sky__world");
        var plain = root.CreateNode("world");
        var marked = root.CreateNode("dome");
        marked.Mesh = model.CreateMesh("dome");
        marked.Mesh.Extras = new JsonObject { ["neversoftSky"] = true, ["neversoftSkyLayer"] = 2 };

        Assert.Equal(0, GlbSky.LayerOf(named));
        Assert.Null(GlbSky.LayerOf(plain));
        Assert.Equal(2, GlbSky.LayerOf(marked));
    }

    // Shading goes through linear light and back, which loses at most one step of 255 per channel (255 comes back 254).
    private static void AssertColour(Rgba32 expected, Rgba32 actual)
    {
        Assert.Equal(expected.A, actual.A);
        Assert.InRange(actual.R, expected.R - 1, expected.R + 1);
        Assert.InRange(actual.G, expected.G - 1, expected.G + 1);
        Assert.InRange(actual.B, expected.B - 1, expected.B + 1);
    }

    private static RenderSubmesh World() => Quad(new(1000f, 0f, -10f), 1f, 1f, new Rgba32(0, 255, 0, 255));

    private static RenderSubmesh Quad(Vector3 centre, float halfWidth, float halfHeight, Rgba32 colour, int? skyLayer = null) =>
        new()
        {
            Positions =
            [
                centre.X - halfWidth, centre.Y - halfHeight, centre.Z, centre.X + halfWidth, centre.Y - halfHeight, centre.Z,
                centre.X + halfWidth, centre.Y + halfHeight, centre.Z, centre.X - halfWidth, centre.Y + halfHeight, centre.Z
            ],
            Triangles = [0, 1, 2, 0, 2, 3],
            IsDoubleSided = true,
            IsUnlit = true,
            BaseColorR = colour.R / 255f,
            BaseColorG = colour.G / 255f,
            BaseColorB = colour.B / 255f,
            SkyLayer = skyLayer
        };

    private static RenderScene Scene(params RenderSubmesh[] submeshes)
    {
        var scene = new RenderScene();
        scene.Submeshes.AddRange(submeshes);
        // As the loader does: the sky counts towards the bounds only when it is all there is.
        var world = submeshes.Where(static submesh => submesh.SkyLayer is null).ToArray();
        foreach (var submesh in world.Length == 0 ? submeshes : world)
        {
            scene.ExpandBounds(submesh.Positions);
        }

        return scene;
    }
}
