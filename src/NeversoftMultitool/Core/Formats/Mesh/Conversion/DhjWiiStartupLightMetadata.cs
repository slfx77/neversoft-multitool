// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The original head-zone startup's temporary time-of-day light.</summary>
internal sealed record DhjWiiStartupLightMetadata(string HeadZone, DhjWiiCourseLight Light)
    : NativeRenderMetadata("wii_gx_startup_light")
{
    internal const string SceneKey = "neversoftWiiGxStartupLight";

    internal Dictionary<string, object?> ToDictionary() => new()
    {
        ["kind"] = Kind,
        ["headZone"] = HeadZone,
        ["startupChecksum"] = Light.StartupChecksum,
        ["scriptChecksum"] = Light.ScriptChecksum,
        ["stateChecksum"] = Light.StateChecksum,
        ["pitch"] = Light.Pitch,
        ["heading"] = Light.Heading,
        ["ambient"] = Light.Ambient,
        ["specularPower"] = Light.SpecularPower
    };
}
