using NeversoftMultitool.Core.Formats.Qb;
using QbValue = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>One playable profile in the original master list, including secret and custom entries.</summary>
internal sealed record Thps3ProProfile(
    string DisplayName, string Id, string ProfileName, string Stance, bool IsPro, bool IsSecret,
    Thps3ProBody Body, IReadOnlyList<Thps3ProSelection> Appearance, float? HeightScale, float? WeightScale,
    string? ScalingMode = null);

/// <summary>The body type's options and gameplay/frontend packages as named by the profile script.</summary>
internal sealed record Thps3ProBody(string Type, string BaseMeshKey, string OptionSet, string AnimationScript,
    string Package, string FrontendPackage);

/// <summary>An authored appearance selection and the optional colour parameters stored on that selection.</summary>
internal sealed record Thps3ProSelection(string Slot, string Description, int? Hue, int? Saturation,
    int? Value, bool? UseDefaultHsv);

/// <summary>Reads the retail PS2 master skater list, its appearance records and the corresponding body options.</summary>
internal static class Thps3ProRoster
{
    /// <summary>Reads profiles in authored order without loading meshes or interpreting script functions.</summary>
    /// <param name="profileScript">The selected installation's parsed SKATE3/Scripts/skater_profile.qb.</param>
    /// <param name="token">Cancels script indexing and profile discovery.</param>
    /// <returns>Playable roster records whose named appearance and body references resolve in the same script.</returns>
    /// <exception cref="InvalidDataException">A required source reference is missing, ambiguous or malformed.</exception>
    internal static IReadOnlyList<Thps3ProProfile> Read(QbFile profileScript, CancellationToken token = default)
    {
        var source = new Thps3ProQb(profileScript, token);
        var bodies = new Dictionary<uint, Thps3ProBody>();
        foreach (var entry in source.RequireGlobal("full_optionset_list").Elements())
        {
            var type = entry.Require("bodytype");
            var body = new Thps3ProBody(type.Name, entry.Require("basicmesh").Name,
                entry.Require("optionset").Text, entry.Require("animscript").Text,
                entry.Require("prefile").Text, entry.Require("frontend_prefile").Text);
            if (!bodies.TryAdd(type.Key, body)) throw source.Bad($"Duplicate body type '{body.Type}'.");
        }

        var profiles = new List<Thps3ProProfile>();
        var seen = new HashSet<uint>();
        foreach (var row in source.RequireGlobal("master_skater_list").Elements())
        {
            token.ThrowIfCancellationRequested();
            var id = row.Require("name");
            if (!seen.Add(id.Key)) throw source.Bad($"Duplicate skater '{id.Name}'.");
            var reference = row.Require("profile");
            var appearance = source.Global(reference.Key) ?? throw source.Bad($"Missing appearance '{reference.Name}'.");
            var type = appearance.Require("body_type").Require("value");
            if (!bodies.TryGetValue(type.Key, out var body)) throw source.Bad($"Missing body type '{type.Name}'.");
            profiles.Add(new Thps3ProProfile(row.Require("display_name").Text, id.Name, reference.Name,
                row.Require("stance").Name, row.Require("is_pro").Boolean, row.Flag("is_secret"), body,
                ReadSelections(appearance), appearance.Field("height_scale")?.Require("scale").Number,
                appearance.Field("weight_scale")?.Require("scale").Number,
                appearance.Field("scaling_mode")?.Require("value").Name));
        }
        if (profiles.Count == 0) throw source.Bad("The master skater list is empty.");
        return profiles.AsReadOnly();
    }

    private static IReadOnlyList<Thps3ProSelection> ReadSelections(QbValue appearance)
    {
        var selected = new List<Thps3ProSelection>();
        foreach (var (key, value) in appearance.Fields())
        {
            if (value is not { Kind: QbTokenType.StartStruct } field || field.Field("desc") is not { } desc) continue;
            selected.Add(new Thps3ProSelection(key.Name, desc.Text, field.Field("h")?.Integer,
                field.Field("s")?.Integer, field.Field("v")?.Integer, field.Field("use_default_hsv")?.Boolean));
        }
        return selected.AsReadOnly();
    }
}
