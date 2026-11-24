using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaDhjCourseGalleryFrameTests(TestPaths paths)
{
    [CorpusFact]
    public void FramesTheOpeningOnCoursesWithPairedAndSingleRoadEdges()
    {
        var path = paths.FindSampleFile("Tony Hawk's Downhill Jam (2006-10-24, GBA - Final)",
            "Tony Hawk's Downhill Jam (USA).gba");
        Assert.SkipWhen(path is null, "Downhill Jam GBA cartridge unavailable.");
        var rom = File.ReadAllBytes(path);
        var courses = GbaDhjCourseCatalog.List(rom);
        var city = GbaDhjCourseGalleryFrame.Read(rom, courses[0]);
        Assert.NotNull(city);
        Assert.Equal(77f, city.RoadScale);
        Assert.True(Vector3.Distance(new Vector3(1, 56.05f, 766.5f), city.Eye) < .01f);
        Assert.InRange(city.Target.Z, 573f, 575f);

        var bonus = GbaDhjCourseGalleryFrame.Read(rom, courses[10]);
        Assert.NotNull(bonus);
        Assert.Equal(0, courses[10].RightEdgePointCount);
        Assert.Equal(80f, bonus.RoadScale);
        Assert.Equal(new Vector3(0, 52, -40), bonus.Eye);
        foreach (var view in new[] { city, bonus })
        {
            var courseBounds = new Bounds3(new Vector3(-100, -2000, -26000), new Vector3(100, 200, 850));
            var camera = view.Create(courseBounds, 1);
            Assert.True(camera.Lens.IsPerspective);
            Assert.True(camera.Pose.Forward.Z < 0 && camera.Pose.Forward.Y < 0);
            Assert.True(camera.Lens.Far > Vector3.Distance(view.Eye, courseBounds.Minimum));
        }
    }
}
