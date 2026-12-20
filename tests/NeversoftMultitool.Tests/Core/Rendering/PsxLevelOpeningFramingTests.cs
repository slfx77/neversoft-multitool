// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class PsxLevelOpeningFramingTests
{
    [Theory]
    [InlineData(655, 202)]
    [InlineData(655, 597)]
    [InlineData(386, 675)]
    public void FitsSeparatedSceneryWithoutBackingAwayToFrameEmptySpace(int width, int height)
    {
        var left = new Bounds3(new Vector3(-100, -8, -14), new Vector3(-20, 3, 15));
        var right = new Bounds3(new Vector3(20, -8, -14), new Vector3(100, 3, 15));
        var bounds = new Bounds3(left.Minimum, right.Maximum);
        var aspect = (float)width / height;
        const float fov = MathF.PI / 3;
        var pose = new PsxLevelOpeningFraming(bounds, [left, right]).Fit(aspect, fov);
        var broad = CameraFraming.Perspective(bounds, pose.Position - bounds.Center,
            Vector3.UnitY, fov, aspect, 0.01);

        Assert.True(pose.Position.Y > bounds.Maximum.Y);
        Assert.True(Vector3.Distance(pose.Position, bounds.Center) < Vector3.Distance(broad.Pose.Position, bounds.Center));
        var view = new CameraFrame(pose, CameraLens.Perspective(fov, 0.1f, 1000), aspect);
        foreach (var box in new[] { left, right })
        {
            for (var corner = 0; corner < 8; corner++)
            {
                var world = new Vector4((corner & 1) == 0 ? box.Minimum.X : box.Maximum.X,
                    (corner & 2) == 0 ? box.Minimum.Y : box.Maximum.Y,
                    (corner & 4) == 0 ? box.Minimum.Z : box.Maximum.Z, 1);
                var clip = Vector4.Transform(world, view.ViewProjection);
                Assert.True(clip.W > 0);
                Assert.InRange(clip.X / clip.W, -0.88f, 0.88f);
                Assert.InRange(clip.Y / clip.W, -0.88f, 0.88f);
                Assert.InRange(clip.Z / clip.W, 0, 1);
            }
        }
    }
}
