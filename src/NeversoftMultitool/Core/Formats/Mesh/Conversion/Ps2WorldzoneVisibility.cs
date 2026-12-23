// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using static NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzonePlacedModels;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Which of a zone's sectors and placed models are there, from their nodes, the state of the story and the viewer's switches.</summary>
internal sealed class Ps2WorldzoneVisibility
{
    /// <summary>How the switch of a story state begins.</summary>
    internal const string StoryStateIdPrefix = "thaw.variant.";

    /// <summary>The switch for the models that only a script creates, such as the cars of one goal.</summary>
    internal const string ScriptedModelsId = "thaw.scripted-models";

    /// <summary>The switch for the parts of the level that only a script creates, such as the broken state of a sign.</summary>
    internal const string ScriptedPartsId = "thaw.scripted-parts";

    /// <summary>How the switch for a kind of item begins, such as the letters to collect.</summary>
    internal const string ItemsIdPrefix = "thaw.items.";

    private readonly bool _isNetworkArchive;
    private readonly bool _showsScriptedParts;
    private readonly HashSet<uint> _storyStates = [];
    private readonly HashSet<string> _shownModels = [];

    /// <summary>Adds the switches of a zone to its document.</summary>
    /// <param name="document">The document.</param>
    /// <param name="sectors">When the zone's sectors are there.</param>
    /// <param name="models">The models that its nodes name.</param>
    /// <param name="choices">What the viewer chose, by the switch.</param>
    /// <param name="isNetworkArchive">Whether this is the zone as network games load it.</param>
    /// <param name="token">Cancels the reading of the story's first state.</param>
    /// <param name="people">When the zone's people are there.</param>
    /// <param name="storySource">The zone's package, when the document does not name it.</param>
    internal Ps2WorldzoneVisibility(ModelDocument document, IReadOnlyCollection<Ps2WorldzoneNodeGates> sectors,
        IReadOnlyCollection<PlacedModel> models, IReadOnlyDictionary<string, bool>? choices, bool isNetworkArchive, CancellationToken token,
        IEnumerable<Ps2WorldzoneNodeGates>? people = null, AssetSource? storySource = null)
    {
        _isNetworkArchive = isNetworkArchive;
        var nodes = models.SelectMany(static model => model.Nodes.Select(node => (model.Model, node.Gates)))
            .Where(node => !isNetworkArchive || !node.Gates.AbsentInNetGames).ToList();
        AddStoryStates(document,
            [.. sectors, .. nodes.Select(static node => node.Gates), .. (people ?? []).Where(gates => !isNetworkArchive || !gates.AbsentInNetGames)],
            choices, storySource ?? (document.NativeSource as Ps2WorldzoneNativeSource)?.Source, token);
        var scriptedParts = sectors.Count(gates => gates is { IsScripted: true, IsOccluder: false } && !(isNetworkArchive && gates.AbsentInNetGames));
        if (scriptedParts > 0)
        {
            _showsScriptedParts = choices?.GetValueOrDefault(ScriptedPartsId) == true;
            document.VisibilityGroups.Add(new ModelVisibilityGroup
            {
                Id = ScriptedPartsId,
                Label = "Level parts that a script creates",
                DefaultEnabled = false,
                IsEnabled = _showsScriptedParts,
                Source = ModelVisibilityGroupSource.TriggerCondition,
                SourceReference = $"nodes without CreatedAtStart ({scriptedParts} nodes)"
            });
        }

        foreach (var group in nodes.Where(static node => node.Gates.IsScripted).GroupBy(static node => ScriptedId(node.Model))
                     .OrderBy(static group => group.Key, StringComparer.Ordinal))
        {
            var isShown = choices?.GetValueOrDefault(group.Key) == true;
            document.VisibilityGroups.Add(new ModelVisibilityGroup
            {
                Id = group.Key,
                Label = LevelItems.Find(group.First().Model)?.Label ?? "Models that a script creates",
                DefaultEnabled = false,
                IsEnabled = isShown,
                Source = ModelVisibilityGroupSource.TriggerCondition,
                SourceReference = $"nodes without CreatedAtStart ({group.Count()} nodes)"
            });
            if (isShown)
            {
                _shownModels.Add(group.Key);
            }
        }
    }

    /// <summary>Why a sector is not there, or null when it is or only the time of day decides.</summary>
    /// <param name="gates">When the sector is there.</param>
    internal string? ExcludeReason(Ps2WorldzoneNodeGates gates)
    {
        if (gates.IsOccluder)
        {
            return "occluder";
        }

        if (_isNetworkArchive && gates.AbsentInNetGames)
        {
            return "absent_in_net_games";
        }

        return gates.CreatedFromVariable != 0 && !_storyStates.Contains(gates.CreatedFromVariable) ? "variant_state_disabled" : null;
    }

    /// <summary>Why a part of the level is not there, or null when it is or only the time of day decides.</summary>
    /// <param name="gates">When the part is there.</param>
    internal string? ExcludePartReason(Ps2WorldzoneNodeGates gates) =>
        ExcludeReason(gates) ?? (gates.IsScripted && !_showsScriptedParts ? "created_by_script" : null);

    /// <summary>The places where a model stands.</summary>
    /// <param name="model">The model.</param>
    internal List<(Vector3 Position, Quaternion Rotation)> Places(PlacedModel model)
    {
        var showsScripted = _shownModels.Contains(ScriptedId(model.Model));
        return [.. model.Nodes.Where(node => ExcludeReason(node.Gates) is null && (showsScripted || !node.Gates.IsScripted))
            .Select(static node => (node.Position, node.Rotation))];
    }

    /// <summary>Whether someone is there: their story state is on, and only a script creates them when that is shown too.</summary>
    /// <param name="gates">When they are there.</param>
    /// <param name="showsScripted">Whether those that only a script creates are shown.</param>
    internal bool IsThere(Ps2WorldzoneNodeGates gates, bool showsScripted) =>
        ExcludeReason(gates) is null && (showsScripted || !gates.IsScripted);

    private static string ScriptedId(string model) =>
        LevelItems.Find(model) is { Folder: var folder } ? ItemsIdPrefix + folder : ScriptedModelsId;

    private void AddStoryStates(ModelDocument document, List<Ps2WorldzoneNodeGates> gates,
        IReadOnlyDictionary<string, bool>? choices, AssetSource? storySource, CancellationToken token)
    {
        var states = gates.Where(static gate => gate.CreatedFromVariable != 0).GroupBy(static gate => gate.CreatedFromVariable)
            .OrderBy(static group => group.Key).ToList();
        var defaults = states.Count > 0 && !_isNetworkArchive && storySource is not null
            ? Ps2WorldzoneStoryDefaults.TryRead(storySource, token)
            : null;
        foreach (var state in states)
        {
            var resolved = QbKey.QbKey.TryResolve(state.Key);
            var label = resolved ?? $"0x{state.Key:X8}";
            if (label.StartsWith("NODEFLAG_", StringComparison.OrdinalIgnoreCase))
            {
                label = label["NODEFLAG_".Length..];
            }

            var id = StoryStateIdPrefix + (resolved ?? state.Key.ToString("X8")).ToLowerInvariant();
            var defaultEnabled = defaults?.Contains(state.Key) == true;
            var isEnabled = choices?.TryGetValue(id, out var selected) == true ? selected : defaultEnabled;
            document.VisibilityGroups.Add(new ModelVisibilityGroup
            {
                Id = id,
                Label = $"Story state: {label}",
                DefaultEnabled = defaultEnabled,
                IsEnabled = isEnabled,
                Source = ModelVisibilityGroupSource.AlternateGeometry,
                SourceReference = $"createdfromvariable {resolved ?? $"0x{state.Key:X8}"} ({state.Count()} nodes)"
            });
            if (isEnabled)
            {
                _storyStates.Add(state.Key);
            }
        }
    }
}
