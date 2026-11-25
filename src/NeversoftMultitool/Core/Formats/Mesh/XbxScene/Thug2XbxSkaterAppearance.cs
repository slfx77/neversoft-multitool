// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Name = NeversoftMultitool.Core.Formats.Mesh.XbxScene.Thug2XbxSkaterRoster.Name;
using Profile = NeversoftMultitool.Core.Formats.Mesh.XbxScene.Thug2XbxSkaterRoster.Profile;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using Value = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Inspects literal default selections without loading assets or applying appearance commands.</summary>
internal static class Thug2XbxSkaterAppearance
{
    /// <summary>A declared slot and option; a null path means its asset declaration was not resolved.</summary>
    /// <remarks>The body_shape slot declares only an identifier and never has an asset path.</remarks>
    internal sealed record Selection(string Slot, Name? Option, string? AssetPath);

    /// <summary>Distinguishes an unavailable appearance from a resolved structure with no selected slots.</summary>
    internal sealed record Inspection(bool AppearanceResolved, IReadOnlyList<Selection> Selections);

    private sealed record Script(QbFile File, Thps3ProQb Values);

    private static readonly string[] SkaterSources =
        ["scripts/game/cas_skater_m.qb", "scripts/game/cas_skater_f.qb", "scripts/game/cas_skater_shared.qb"];
    private static readonly string[] PedSources = ["scripts/cas_ped_m.qb", "scripts/cas_ped_f.qb"];
    private static readonly string[] GraphicSources = ["scripts/game/decks.qb"];
    private static readonly string[] AppearanceSources = [.. SkaterSources, "scripts/profile_ped.qb"];

    /// <summary>Reads the claimed profile's appearance and option tables from its catalog's exact script owner.</summary>
    /// <remarks>Returns detached strings and checksums; malformed scripts and cancellation remain failures.</remarks>
    internal static Inspection Read(Thug2XbxSkaterCatalog catalog, Profile profile, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(profile);
        token.ThrowIfCancellationRequested();
        if (!catalog.Profiles.Any(candidate => ReferenceEquals(candidate, profile)))
        {
            throw new ArgumentException("The selected profile does not belong to this catalog.", nameof(profile));
        }
        return catalog.ReadScripts(read => Inspect(read, profile, token), token) ?? new Inspection(false, []);
    }

    private static Inspection Inspect(Func<string, byte[]?> read, Profile profile, CancellationToken token)
    {
        var scripts = new Dictionary<string, Script?>(StringComparer.Ordinal);
        Script? GetScript(string path)
        {
            token.ThrowIfCancellationRequested();
            if (!scripts.TryGetValue(path, out var script))
            {
                script = Parse(read, path, token);
                scripts.Add(path, script);
            }
            return script;
        }

        // The catalog can reopen its owner. Do not combine a stale profile selection with changed script declarations.
        var profiles = GetScript("scripts/game/skater/skater_profile.qb");
        if (profiles is null || !MatchesProfile(profiles.Values, profile, token))
        {
            return new Inspection(false, []);
        }

        Script? owner = null;
        Value? declaration = null;
        foreach (var path in AppearanceSources)
        {
            var candidate = GetScript(path);
            if (candidate?.Values.Global(profile.Appearance.Key) is not { } value)
            {
                continue;
            }
            if (owner is not null || value.Kind != QbTokenType.StartStruct)
            {
                return new Inspection(false, []);
            }
            owner = candidate;
            declaration = value;
        }
        if (owner is null || declaration is not { } appearance)
        {
            return new Inspection(false, []);
        }

        var selected = new List<Selection>();
        var seen = new HashSet<uint>();
        foreach (var field in appearance.Fields())
        {
            token.ThrowIfCancellationRequested();
            var slot = Slot(field.Key.Key);
            if (slot is null)
            {
                continue;
            }
            if (!seen.Add(field.Key.Key))
            {
                throw owner.Values.Bad($"Repeated appearance selection '{slot}'.");
            }
            if (slot == "body_shape")
            {
                selected.Add(new Selection(slot, ReadName(owner, field.Data), null));
                continue;
            }
            var option = field.Data is { Kind: QbTokenType.StartStruct } selection
                ? ReadName(owner, selection.Field("desc_id")) : null;
            var path = option is null ? null : ReadAsset(GetScript, slot, option.Key, token);
            selected.Add(new Selection(slot, option, path));
        }
        token.ThrowIfCancellationRequested();
        return new Inspection(true, selected.AsReadOnly());
    }

    private static Script? Parse(Func<string, byte[]?> read, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (read(path) is not { } bytes)
        {
            return null;
        }
        var file = Thug2XbxSkaterRoster.Parse(bytes, path, token);
        return new Script(file, new Thps3ProQb(file, token));
    }

    private static bool MatchesProfile(Thps3ProQb source, Profile profile, CancellationToken token)
    {
        if (source.Global(QbChecksum.HashLower("master_skater_list")) is not { Kind: QbTokenType.StartArray } rows)
        {
            return false;
        }
        var matches = 0;
        var sameAppearance = false;
        foreach (var row in rows.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind == QbTokenType.StartStruct && row.Field("name") is { Kind: QbTokenType.Name } name
                && name.Key == profile.Key)
            {
                matches++;
                sameAppearance = row.Field("default_appearance") is { Kind: QbTokenType.Name } appearance
                    && appearance.Key == profile.Appearance.Key;
            }
        }
        return matches == 1 && sameAppearance;
    }

    private static string? Slot(uint key)
    {
        if (key == QbChecksum.HashLower("body"))
        {
            return "body";
        }
        if (key == QbChecksum.HashLower("ped_body"))
        {
            return "ped_body";
        }
        if (key == QbChecksum.HashLower("board"))
        {
            return "board";
        }
        if (key == QbChecksum.HashLower("deck_graphic"))
        {
            return "deck_graphic";
        }
        if (key == QbChecksum.HashLower("griptape"))
        {
            return "griptape";
        }
        return key == QbChecksum.HashLower("body_shape") ? "body_shape" : null;
    }

    private static Name? ReadName(Script source, Value? value)
    {
        if (value is not { Kind: QbTokenType.Name } name)
        {
            return null;
        }
        var text = source.File.LocalNames.TryGetValue(name.Key, out var local)
            && QbChecksum.HashLower(local) == name.Key ? local : $"0x{name.Key:X8}";
        return new Name(name.Key, text);
    }

    private static string? ReadAsset(Func<string, Script?> read, string slot, uint option, CancellationToken token)
    {
        var sources = slot switch
        {
            "deck_graphic" or "griptape" => GraphicSources,
            "ped_body" => PedSources,
            _ => SkaterSources
        };
        Value? selected = null;
        foreach (var path in sources)
        {
            token.ThrowIfCancellationRequested();
            var script = read(path);
            if (script?.Values.Global(QbChecksum.HashLower(slot)) is not { Kind: QbTokenType.StartArray } options)
            {
                continue;
            }
            foreach (var row in options.Elements())
            {
                token.ThrowIfCancellationRequested();
                if (row.Kind != QbTokenType.StartStruct || row.Field("desc_id") is not { Kind: QbTokenType.Name } id
                    || id.Key != option)
                {
                    continue;
                }
                if (selected.HasValue)
                {
                    return null;
                }
                selected = row;
            }
        }
        var asset = selected?.Field(slot is "body" or "ped_body" or "board" ? "mesh" : "with");
        return asset is { Kind: QbTokenType.String } literal ? literal.Text : null;
    }
}
