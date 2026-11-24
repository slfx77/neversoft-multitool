using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Evaluates the THPS3 PS2 profile's material colors for its registered skater parts.</summary>
internal static class Thps3ProOutfitColors
{
    internal static Dictionary<string, Vector4> Read(AssetSource source, Thps3ProProfile profile,
        Thps3ProAppearanceSources appearance, Action<string, byte[]>? observe, CancellationToken token)
    {
        var colors = new Dictionary<string, Vector4>(StringComparer.OrdinalIgnoreCase);
        var head = appearance.Parts.SingleOrDefault(part => part.Slot.Equals("head", StringComparison.OrdinalIgnoreCase));
        if (head?.SkinColor is { } skin)
        {
            colors["skin"] = colors["head"] = MaterialColor(skin);
        }

        // 1FFC58 tests existence and the value of use_default_hsv before reading any HSV fields.
        var custom = profile.Appearance.Where(selection => selection.UseDefaultHsv == false)
            .ToDictionary(selection => selection.Slot, StringComparer.OrdinalIgnoreCase);
        if (custom.Count == 0) return colors;
        const string name = "casmenu.qb";
        var bytes = source.TryReadRelativeCompanion(name) ??
            throw new InvalidDataException($"The authored colors for {profile.DisplayName} need the original {name}.");
        observe?.Invoke("scripts/" + name, bytes);
        var script = new Thps3ProQb(ScriptAssetParser.ParseQb(new BufferedAssetSource(name, name, bytes), token), token);

        // 1FEAA8..1FEB48 visits editable_cas_options in order, selecting only entries with allow_edit_hsv.
        foreach (var option in script.RequireGlobal("editable_cas_options").Elements())
        {
            token.ThrowIfCancellationRequested();
            if (option.Flag("allow_edit_hsv") && custom.TryGetValue(option.Require("array_name").Name, out var selection))
            {
                if (selection.Hue is not { } h || selection.Saturation is not { } s || selection.Value is not { } v)
                    throw script.Bad($"Incomplete HSV for {profile.DisplayName}'s {selection.Slot}.");
                colors[selection.Slot] = MaterialColor(new Thps3ProHsv(h, s, v));
            }
        }
        return colors;
    }

    // 1152F0..11533C registers the first two runtime base atomics as skin and boarddown.
    // 11557C and 1FFA60 register the first runtime atomic of an added mesh under its own slot key.
    // The clump reader prepends atomics, so runtime atomic zero is the last one in the source file.
    internal static string? RegisteredSlot(Thps3ProGeometryOrigin origin, Thps3ProOutfitMesh input, RwDffClump clump)
    {
        var runtimeIndex = clump.Atomics.Length - 1 - origin.SourceAtomicIndex;
        if (origin.InputIndex == 0)
            return runtimeIndex switch { 0 => "skin", 1 => "boarddown", _ => null };
        return runtimeIndex == 0 ? input.Slot : null;
    }

    // 123328..123424 converts degrees and fractional S/V to RGB. 111948..111984 truncates RGB*255.
    private static Vector4 MaterialColor(Thps3ProHsv color)
    {
        if (color.Hue is < 0 or >= 360 || color.Saturation is < 0 or > 100 || color.Value is < 0 or > 100)
            throw new NotSupportedException($"Unsupported outfit HSV ({color.Hue}, {color.Saturation}, {color.Value}).");
        var v = color.Value / 100f;
        var s = color.Saturation / 100f;
        var h = color.Hue / 60f;
        var sector = (int)h;
        var fraction = h - sector;
        var low = v * (1f - s);
        var falling = v * (1f - s * fraction);
        var rising = v * (1f - s * (1f - fraction));
        var rgb = sector switch
        {
            0 => new Vector3(v, rising, low),
            1 => new Vector3(falling, v, low),
            2 => new Vector3(low, v, rising),
            3 => new Vector3(low, falling, v),
            4 => new Vector3(rising, low, v),
            _ => new Vector3(v, low, falling)
        };
        return new Vector4((byte)(rgb.X * 255f), (byte)(rgb.Y * 255f), (byte)(rgb.Z * 255f), 255f) / 255f;
    }
}
