using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Chooses original outfit ramp colors with a directional inspection light on the prepared flat faces.</summary>
internal sealed class GbaSkaterInspectionLight
{
    private readonly Vector3 _direction;
    private readonly Vector4[][] _linearRamps;

    private GbaSkaterInspectionLight(Vector3 direction, IReadOnlyList<Vector4[]> displayRamps)
    {
        _direction = Vector3.Normalize(direction);
        _linearRamps = displayRamps.Select(ramp => ramp.Select(color => PsxGeometryHelpers.DisplayRgbToLinear(color)).ToArray()).ToArray();
    }

    internal static GbaSkaterInspectionLight? TryCreate(ModelDocument document, Vector3 direction)
    {
        var lengthSquared = direction.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared <= 0 ||
            document.NativeSource is not GbaModelNativeSource { InspectionShadeRamps: { } ramps } ||
            ramps.Count != document.Materials.Count)
        {
            return null;
        }
        for (var i = 0; i < ramps.Count; i++)
        {
            if (ramps[i].Length != GbaSkaterOutfitPalette.ShadeCount ||
                ramps[i][GbaSkaterOutfitPalette.MiddleShade] != document.Materials[i].BaseColor)
            {
                return null;
            }
        }
        return new GbaSkaterInspectionLight(direction, ramps);
    }

    internal Vector4 VertexColor(ModelVertex vertex, int material)
    {
        // Rest geometry already has a unit geometric face normal on each expanded corner.
        var incident = Math.Clamp(Vector3.Dot(vertex.Normal, _direction), -1f, 1f);
        var shade = (int)MathF.Round((incident + 1f) * 0.5f * (GbaSkaterOutfitPalette.ShadeCount - 1));
        return vertex.Color * _linearRamps[material][shade];
    }
}
