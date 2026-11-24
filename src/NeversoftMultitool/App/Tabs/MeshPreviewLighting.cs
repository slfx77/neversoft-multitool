// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool;

/// <summary>Lights the visible side of a PS2 skater for model inspection.</summary>
internal static class MeshPreviewLighting
{
    // PS2 texture modulation uses 128 as neutral, so a fully lit white packet doubles the texel.
    internal const float KeyIntensity = 0.46f;
    internal static readonly Vector3 Fill = new(0.29f);

    // The gallery and initial Models camera see the skater from its positive-Z side.
    internal static readonly Vector3 SkaterKey = Vector3.Normalize(new(-0.45f, 0.45f, 1f));

    internal static Vector3 FromCamera(CameraPose camera) =>
        Vector3.Normalize(-camera.Forward + 0.4f * camera.Up - 0.25f * camera.Right);
}
