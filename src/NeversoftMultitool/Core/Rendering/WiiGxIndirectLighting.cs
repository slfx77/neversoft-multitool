// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>The two original indirect XF matrices and the view-dependent unit 7 image.</summary>
internal sealed class WiiGxIndirectLighting(float pitch, float heading, float ambient, float specularPower)
{
    private const float RadiansPerDegree = MathF.PI / 180f;
    private const int LookupSize = 64;

    // System.Numerics uses row vectors. The retail XF matrices use the inverse
    // of the heading-then-pitch orientation in the native column-vector convention.
    private readonly Matrix4x4 _toLightSpace =
        Matrix4x4.CreateRotationY(-heading * RadiansPerDegree) *
        Matrix4x4.CreateRotationX(-(270f + pitch) * RadiansPerDegree);

    internal static WiiGxIndirectLighting? Read(JsonNode? sceneExtras)
    {
        if (sceneExtras is not JsonObject extras || extras[DhjWiiStartupLightMetadata.SceneKey] is not JsonObject state ||
            state["kind"] is not JsonValue kind || !kind.TryGetValue<string>(out var name) || name != "wii_gx_startup_light" ||
            !Number("pitch", out var pitch) || !Number("heading", out var heading) ||
            !Number("ambient", out var ambient) || ambient is < 0f or > 1f ||
            !Number("specularPower", out var specular) || specular < 0f || !float.IsFinite(255f * specular))
        {
            return null;
        }
        return new(pitch, heading, ambient, specular);

        bool Number(string key, out float value)
        {
            value = 0;
            return state[key] is JsonValue field && field.TryGetValue(out value) && float.IsFinite(value);
        }
    }

    internal WiiGxTextureSampler CreateLookup(Vector3 cameraForward)
    {
        var direction = Vector3.TransformNormal(Vector3.Normalize(cameraForward), _toLightSpace);
        return WiiGxIndirectFragment.CreateLookupSampler(ambient, specularPower, direction);
    }

    internal WiiGxIndirectCoordinates Generate(Vector2 baseUv, NgcWiiNormalBasis basis,
        Vector2 baseDimensions, Vector2 auxiliaryDimensions)
    {
        // NMT stores UV0 with V flipped to pair it with its decoded PNG. XF's
        // generated coordinates are already in the original GX row convention.
        var baseCoordinate = new Vector2(baseUv.X, 1f - baseUv.Y) * baseDimensions;
        var tangent = XY(Vector3.TransformNormal(basis.Tangent, _toLightSpace)) * auxiliaryDimensions;
        var binormal = XY(Vector3.TransformNormal(basis.Binormal, _toLightSpace)) * auxiliaryDimensions;
        var lookup = (XY(Vector3.TransformNormal(basis.Normal, _toLightSpace)) + Vector2.One) * (LookupSize / 2f);
        return new(baseCoordinate, tangent, binormal, lookup);
    }

    private static Vector2 XY(Vector3 value) => new(value.X, value.Y);
}

internal readonly record struct WiiGxIndirectCoordinates(Vector2 Base, Vector2 Tangent, Vector2 Binormal, Vector2 Lookup)
{
    internal static WiiGxIndirectCoordinates Lerp(WiiGxIndirectCoordinates a, WiiGxIndirectCoordinates b, float weight) =>
        new(Vector2.Lerp(a.Base, b.Base, weight), Vector2.Lerp(a.Tangent, b.Tangent, weight),
            Vector2.Lerp(a.Binormal, b.Binormal, weight), Vector2.Lerp(a.Lookup, b.Lookup, weight));
}
