// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.Presentation;
using XbxParkScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>An inspection camera anchored at Training's original single-player restart.</summary>
internal sealed record P8Ps3TrainingCamera(Vector3 Restart, Vector3 EnclosureCenter)
{
    private const uint DefaultRestart = 0x91C31B03;
    private const uint EnclosureSector = 0x9E3EED78;
    private const float EyeHeight = 1.65f;

    internal static P8Ps3TrainingCamera? Read(Thps3ProQb.Value[] nodes, XbxParkScene scene)
    {
        var defaults = nodes.Where(node => node.Field("Name")?.Key == DefaultRestart).Take(2).ToArray();
        var enclosures = scene.Sectors.Where(sector => sector.Checksum == EnclosureSector).Take(2).ToArray();
        if (defaults is not [var restart] || enclosures is not [var enclosure] ||
            restart.Field("Class")?.Key != 0x1806DDF8 ||
            restart.Field("Type")?.Key != 0x41639CE5 || !restart.Flag("CreatedAtStart"))
        {
            return null;
        }

        var position = restart.Require("Pos").Vector;
        var eye = position + Vector3.UnitY * EyeHeight;
        var center = enclosure.BsphereCenter;
        return Vector3.Clamp(position, enclosure.BboxMin, enclosure.BboxMax) == position &&
               Vector3.Clamp(eye, enclosure.BboxMin, enclosure.BboxMax) == eye &&
               (position.X != center.X || position.Z != center.Z)
            ? new P8Ps3TrainingCamera(position, center) : null;
    }

    internal CameraFrame? CreateFrame(float scale)
    {
        if (!(scale > 0) || !float.IsFinite(scale))
        {
            return null;
        }

        var eye = (Restart + Vector3.UnitY * EyeHeight) * scale;
        // Look into the enclosure from the restart. The game's cinematic camera uses separate script data.
        var target = new Vector3(EnclosureCenter.X, Restart.Y, EnclosureCenter.Z) * scale;
        try
        {
            var pose = CameraPose.LookAt(eye, target, Vector3.UnitY);
            return new CameraFrame(pose, CameraLens.AuthoredPerspective(Math.PI / 3, near: 0.06 * scale), 1);
        }
        catch (Exception failure) when (failure is ArgumentException or ArithmeticException)
        {
            return null; // The scene can still load if its scale exceeds the camera's numeric range.
        }
    }
}
