using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Combines the PSX mechanisms which select geometry at runtime: level TRG
///     visibility ranges, conservative character leaf variants, the parts a
///     game's code hides on a figure (<see cref="PsxSpiderManPartMasks" />) and
///     the models a main-menu table shows one at a time
///     (<see cref="PsxMenuModelChoices" />).
/// </summary>
internal static class PsxVisibilityResolver
{
    /// <summary>Finds the file's groups and applies the overrides to them.</summary>
    /// <param name="source">The model's source; a level's trigger companion is looked up beside it.</param>
    /// <param name="fileName">The model's file name.</param>
    /// <param name="file">The parsed model.</param>
    /// <param name="overrides">The caller's states by group identifier; a group without one keeps its default.</param>
    /// <param name="spiderManShell">
    ///     The Spider-Man shell.bin tables the import read beside the model. Null, as for every other game, gives no
    ///     menu choices and no part masks.
    /// </param>
    /// <returns>The groups with their states and the hidden object indices.</returns>
    internal static PsxVisibilitySelection Resolve(
        AssetSource source,
        string fileName,
        PsxMeshFile file,
        IReadOnlyDictionary<string, bool>? overrides,
        PsxSpiderManShell? spiderManShell = null)
    {
        return Select(FindDefinitions(source, fileName, file, spiderManShell), overrides);
    }

    /// <summary>Applies the overrides to the definitions and collects the objects the result hides.</summary>
    /// <param name="definitions">The file's groups in their authored order.</param>
    /// <param name="overrides">The caller's states by group identifier; a group without one keeps its default.</param>
    /// <returns>The groups with their states and the hidden object indices.</returns>
    internal static PsxVisibilitySelection Select(
        IReadOnlyList<PsxVisibilityGroupDefinition> definitions,
        IReadOnlyDictionary<string, bool>? overrides)
    {
        if (definitions.Count == 0)
        {
            return PsxVisibilitySelection.Empty;
        }

        var enabled = SelectStates(definitions, overrides);
        var descriptors = new List<ModelVisibilityGroup>(definitions.Count);
        var hiddenObjects = new HashSet<int>();
        for (var index = 0; index < definitions.Count; index++)
        {
            var definition = definitions[index];
            descriptors.Add(new ModelVisibilityGroup
            {
                Id = definition.Id,
                Label = definition.Label,
                DefaultEnabled = definition.DefaultEnabled,
                IsEnabled = enabled[index],
                Source = definition.Source,
                SourceReference = definition.SourceReference,
                ExclusiveSetId = definition.ExclusiveSetId,
                ExclusiveSetNeedsOne = definition.ExclusiveSetNeedsOne
            });

            // A trigger range has no disabled-state geometry, whereas an
            // alternate leaf swaps the default and alternate objects.
            hiddenObjects.UnionWith(enabled[index]
                ? definition.VisibleWhenDisabledObjectIndices
                : definition.VisibleWhenEnabledObjectIndices);
        }

        return new PsxVisibilitySelection(descriptors, hiddenObjects);
    }

    private static IReadOnlyList<PsxVisibilityGroupDefinition> FindDefinitions(
        AssetSource source,
        string fileName,
        PsxMeshFile file,
        PsxSpiderManShell? spiderManShell)
    {
        if (!PsxGeometryHelpers.UsesCombinedPsxCharacterAssembly(file))
        {
            var triggerRanges = PsxTriggerVisibilityResolver.FindVisibilityGroups(source, fileName, file);
            var menuModels = PsxMenuModelChoices.Build(spiderManShell, fileName, file);
            if (menuModels.Count == 0)
            {
                return triggerRanges;
            }

            var combined = new List<PsxVisibilityGroupDefinition>(triggerRanges.Count + menuModels.Count);
            combined.AddRange(triggerRanges);
            combined.AddRange(menuModels);
            return combined;
        }

        var partMasks = PsxSpiderManPartMasks.TryMatch(fileName, file, spiderManShell);
        var definitions = BuildAlternateGeometryGroups(file, fileName, partMasks);
        if (partMasks is not null)
        {
            definitions.AddRange(partMasks.Definitions);
        }

        return definitions;
    }

    /// <summary>Decides each group's state.</summary>
    /// <remarks>
    ///     Within an exclusive set a choice the overrides turn on wins over a
    ///     choice that is on only by default, and among several the first
    ///     authored one wins: a malformed or non-UI caller can submit more than
    ///     one. A set that needs one choice and is left with none gets its
    ///     default choice, or its first choice when none is a default.
    /// </remarks>
    private static bool[] SelectStates(
        IReadOnlyList<PsxVisibilityGroupDefinition> definitions,
        IReadOnlyDictionary<string, bool>? overrides)
    {
        var requested = new bool?[definitions.Count];
        for (var index = 0; index < definitions.Count; index++)
        {
            requested[index] = overrides is not null &&
                               overrides.TryGetValue(definitions[index].Id, out var selected)
                ? selected
                : null;
        }

        var enabled = new bool[definitions.Count];
        var takenSets = new HashSet<string>(StringComparer.Ordinal);
        TakeChoices(definitions, requested, enabled, takenSets, overridden: true);
        TakeChoices(definitions, requested, enabled, takenSets, overridden: false);
        FillNeedsOneSets(definitions, enabled, takenSets, defaultsOnly: true);
        FillNeedsOneSets(definitions, enabled, takenSets, defaultsOnly: false);
        return enabled;
    }

    private static void TakeChoices(
        IReadOnlyList<PsxVisibilityGroupDefinition> definitions,
        bool?[] requested,
        bool[] enabled,
        HashSet<string> takenSets,
        bool overridden)
    {
        for (var index = 0; index < definitions.Count; index++)
        {
            if (requested[index].HasValue != overridden)
            {
                continue;
            }

            var definition = definitions[index];
            var wanted = requested[index] ?? definition.DefaultEnabled;
            enabled[index] = wanted &&
                             (definition.ExclusiveSetId is not { } exclusiveSetId ||
                              takenSets.Add(exclusiveSetId));
        }
    }

    private static void FillNeedsOneSets(
        IReadOnlyList<PsxVisibilityGroupDefinition> definitions,
        bool[] enabled,
        HashSet<string> takenSets,
        bool defaultsOnly)
    {
        for (var index = 0; index < definitions.Count; index++)
        {
            var definition = definitions[index];
            if (definition is { ExclusiveSetNeedsOne: true, ExclusiveSetId: { } exclusiveSetId } &&
                (definition.DefaultEnabled || !defaultsOnly) &&
                takenSets.Add(exclusiveSetId))
            {
                enabled[index] = true;
            }
        }
    }

    private static List<PsxVisibilityGroupDefinition> BuildAlternateGeometryGroups(
        PsxMeshFile file,
        string fileName,
        PsxSpiderManPartMasks? partMasks)
    {
        // A leaf pair whose two parts the game draws together is not a choice.
        var alternateLeaves = PsxMeshSemantics.FindAlternateLeafObjectGroups(file)
            .Where(group => partMasks?.DrawsBoth(group.DefaultObjectIndex, group.AlternateObjectIndex) != true)
            .ToArray();
        if (alternateLeaves.Length == 0)
        {
            return [];
        }

        var definitions = new List<PsxVisibilityGroupDefinition>(alternateLeaves.Length);
        var assetHash = QbKey.QbKey.Hash(
            Path.GetFileNameWithoutExtension(fileName).ToUpperInvariant());
        var alternateSetSizes = alternateLeaves
            .GroupBy(static group => (
                group.ParentObjectIndex,
                group.DefaultObjectIndex))
            .ToDictionary(static group => group.Key, static group => group.Count());
        foreach (var group in alternateLeaves)
        {
            var defaultMeshIndex = PsxMeshSemantics.GetCharacterMeshIndex(
                file, group.DefaultObjectIndex);
            var alternateMeshIndex = PsxMeshSemantics.GetCharacterMeshIndex(
                file, group.AlternateObjectIndex);
            var defaultName = PsxGeometryHelpers.ResolvePsxMeshName(file, defaultMeshIndex);
            var alternateName = PsxGeometryHelpers.ResolvePsxMeshName(file, alternateMeshIndex);
            var id = $"psx.alt.{assetHash:X8}.{group.ParentObjectIndex:D3}." +
                     $"{group.DefaultObjectIndex:D3}.{group.AlternateObjectIndex:D3}";
            var exclusiveSetId = alternateSetSizes[(
                group.ParentObjectIndex,
                group.DefaultObjectIndex)] > 1
                ? $"psx.altset.{assetHash:X8}.{group.ParentObjectIndex:D3}." +
                  $"{group.DefaultObjectIndex:D3}"
                : null;

            definitions.Add(new PsxVisibilityGroupDefinition(
                id,
                $"{alternateName} instead of {defaultName}",
                false,
                ModelVisibilityGroupSource.AlternateGeometry,
                $"PSX objects {group.DefaultObjectIndex} / {group.AlternateObjectIndex}, " +
                $"parent {group.ParentObjectIndex}",
                exclusiveSetId,
                new HashSet<int> { group.AlternateObjectIndex },
                new HashSet<int> { group.DefaultObjectIndex }));
        }

        return definitions;
    }
}
