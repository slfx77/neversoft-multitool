using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugGameMidletSceneRendererTests
{
    [Fact]
    public void AuthoredView_PreservesNativeRepeatPrecedenceClippingAndOrderedPlacement()
    {
        var (fixture, skater) = ViewFixture();
        var before = (byte[])fixture.Resource.Clone();
        var scene = ThugGameMidletSceneFile.Parse(fixture.Resource);
        var sprites = ThugGameMidletSpriteFile.Parse(skater.Box, skater.Seq, scene.ResourceFile);
        var view = ThugGameMidletSceneRenderer.Render(scene, sprites, 0);
        Assert.Equal(before, fixture.Resource);
        Assert.Equal(128, view.Width);
        Assert.Equal(80, view.Height);
        Assert.Equal(0, view.CameraX);
        Assert.Equal(0, view.PlayerInstanceIndex);
        Assert.Equal([1], view.CandidateOrder);
        Assert.Equal(2, view.VisibleDraws.Count(item => item.Kind == "object"));
        Assert.Single(view.VisibleDraws, item => item.Kind == "player");
        Assert.Equal([66, 68],
            view.VisibleDraws.Where(item => item.Kind == "object").Select(item => item.ClipX));
        AssertPixel(view, 64, 79, [0, 255, 37, 255]);
        AssertPixel(view, 65, 79, [1, 254, 37, 255]);
        AssertPixel(view, 66, 79, [0, 255, 37, 255]);
        AssertPixel(view, 69, 79, [1, 254, 37, 255]);
        // X takes precedence over simultaneous Y repetition; no copy above.
        AssertPixel(view, 66, 78, [32, 32, 224, 255]);
        Assert.Contains("zero elapsed time", view.Snapshot);
    }

    [Fact]
    public void InitialGoalAlternates_AreReportedAndHiddenWithoutChangingAuthoredState()
    {
        var (fixture, skater) = ViewFixture();
        fixture.Write16("instances", 2 + 20 + 7, 256);
        var scene = ThugGameMidletSceneFile.Parse(fixture.Resource);
        var view = ThugGameMidletSceneRenderer.Render(scene,
            ThugGameMidletSpriteFile.Parse(skater.Box, skater.Seq, scene.ResourceFile), 0);
        Assert.Equal([1], view.HiddenInitialAlternates);
        Assert.Equal(256, scene.Instances[1].StateBits);
        Assert.DoesNotContain(view.VisibleDraws, item => item.Kind == "object");
        AssertPixel(view, 66, 79, [32, 32, 224, 255]);
    }

    [Theory]
    [InlineData("player")]
    [InlineData("image")]
    [InlineData("stride")]
    [InlineData("dimensions")]
    [InlineData("level")]
    public void UnsupportedPreviewInputs_FailExplicitly(string kind)
    {
        var (fixture, skater) = ViewFixture();
        if (kind == "player")
        {
            BinaryPrimitives.WriteInt32LittleEndian(
                fixture.Resource.AsSpan(4 + fixture.Offsets["definitions"] + 22 + 15), 4);
        }

        if (kind == "image")
        {
            fixture.Write8("definitions", 3, 0);
        }

        if (kind == "stride")
        {
            fixture.Write16("definitions", 3 + 9, 0);
        }

        var scene = ThugGameMidletSceneFile.Parse(fixture.Resource);
        var sprites = ThugGameMidletSpriteFile.Parse(skater.Box, skater.Seq, scene.ResourceFile);
        Assert.Throws<InvalidDataException>(() => ThugGameMidletSceneRenderer.Render(scene, sprites,
            kind == "level" ? 7 : 0, 128, kind == "dimensions" ? 80 : 160));
    }

    internal static (GameMidletSceneFixture Scene, GameMidletFixture Skater) ViewFixture()
    {
        var fixture = GameMidletSceneFixture.Create();
        var skater = GameMidletFixture.Create();
        for (var i = 0; i < 32; i++)
        {
            skater.Box[1 + i * 10 + 5] = 20; // Native origin Y = 21-20 = 1.
        }

        fixture.Write8("definitions", 3, 1);
        for (var i = 0; i < 7; i++)
        {
            fixture.Write16("definitions", 4 + i * 2, new short[] { 0, 0, 2, 1, 2, 1, 1 }[i]);
        }

        BinaryPrimitives.WriteInt32LittleEndian(fixture.Resource.AsSpan(4 + fixture.Offsets["definitions"] + 22 + 15),
            1);
        fixture.Write8("backgrounds", 3, 64); // Retained but explicitly suppressed by native flag.
        fixture.Write8("instances", 2, 1);
        fixture.Write8("instances", 22, 0);
        for (var index = 0; index < 2; index++)
        {
            var start = 2 + index * 20;
            fixture.Write16("instances", start + 1, (short)(64 + index * 2));
            fixture.Write16("instances", start + 3, 0);
            fixture.Write16("instances", start + 5, 0);
            fixture.Write16("instances", start + 7, 0);
            fixture.Write8("instances", start + 9, 0);
            fixture.Write16("instances", start + 10, 4);
            fixture.Write16("instances", start + 12, 2);
            fixture.Write16("instances", start + 14, 1);
        }

        // Native candidate lists omit the player, which s() inserts using
        // the projected overlap tests. Keep one object in each bucket.
        fixture.Write16("adjacency", 0, 8);
        fixture.Write16("adjacency", 4, 7);
        fixture.Write16("adjacency", 6, 8);
        fixture.Write8("adjacency", 9, 1);
        fixture.ReplaceMetadata(ThugGameMidletFile.Parse(fixture.Resource).Metadata[..^1]);
        return (fixture, skater);
    }

    private static void AssertPixel(ThugGameMidletSceneView view, int x, int y, byte[] expected)
    {
        Assert.Equal(expected, view.Pixels.AsSpan((y * view.Width + x) * 4, 4).ToArray());
    }
}