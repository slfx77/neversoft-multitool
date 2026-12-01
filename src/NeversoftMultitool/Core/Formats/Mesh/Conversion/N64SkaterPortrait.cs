// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Frames the original THPS2 Nintendo 64 roster's rigid head geometry.</summary>
internal sealed class N64SkaterPortrait(string outfitId)
{
    // Caballero's original display list uses matrix 12 for his head and 15 for his right bicep.
    private readonly string _headMesh = outfitId == "cab" ? "n64_0000_part012" : "n64_0000_part015";

    internal bool TryFrame(ScenePoseWorkspace pose, Bounds3 fullActor, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        frame = null;
        if (!pose.HasPose || SkaterPortraitCamera.CreateBaseline(fullActor, Vector3.UnitZ, aspect) is not { } baseline)
        {
            return false;
        }

        var minimum = new Vector2(float.PositiveInfinity);
        var maximum = new Vector2(float.NegativeInfinity);
        for (var index = 0; index < pose.Instances.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var instance = pose.Instances[index];
            var name = pose.Document.Meshes[instance.MeshIndex].Name;
            if (!pose.IsNodeVisible(instance.NodeIndex) ||
                (name != _headMesh && !name.StartsWith(_headMesh + "__overlay", StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (var point in pose.GetWorldPositions(index).Span)
            {
                var screen = SkaterPortraitCamera.Project(baseline.Pose, point);
                minimum = Vector2.Min(minimum, screen);
                maximum = Vector2.Max(maximum, screen);
            }
        }

        frame = SkaterPortraitCamera.Crop(baseline, minimum, maximum);
        return frame is not null;
    }
}
