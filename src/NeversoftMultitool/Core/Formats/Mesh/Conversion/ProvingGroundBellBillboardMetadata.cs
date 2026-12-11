// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The original Bell ScreenAligned POSITION1 pivot in model-document coordinates.</summary>
internal sealed record ProvingGroundBellBillboardMetadata(Vector3 Pivot)
    : NativeRenderMetadata("proving_ground_bell_billboard")
{
    internal SceneBillboard ToSceneBillboard() =>
        new(SceneBillboardAim.CameraPlane, lockedAxis: null, rigid: true, pivot: Pivot, anchor: Pivot,
            front: Vector3.UnitZ, up: Vector3.UnitY, roll: SceneBillboardRoll.Camera);
}
