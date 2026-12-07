// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Offers the models of a file the Spider-Man (PlayStation) main menu shows one at a time as a set of choices of
///     which exactly one is on, the way the menu draws them: the highlighted record's model, alone.
/// </summary>
/// <remarks>
///     shell.bin's main-menu table (40-byte records: label, id, file, model) points one item at the highlighted
///     record each pass, and the record's model indexes the file's meshes (SLUS_008.75 0x80073428-0x80073444). A file
///     takes part only when it is not a super and the records that name it cover every object in it: icons.psx
///     (memory 0, records 2, special 3, gallery 1) does, items.psx (model 5 of 9 objects) does not. The menu opens on
///     records that name items.psx, so no icon is the game's first; the first record in table order is the default.
/// </remarks>
internal static class PsxMenuModelChoices
{
    /// <summary>Builds one choice per distinct model of the menu records that name the file, in table order.</summary>
    /// <param name="shell">The shell.bin tables the import read beside the model, or null when there are none.</param>
    /// <param name="fileName">The model's file name; its stem is compared with each record's file.</param>
    /// <param name="file">The parsed model.</param>
    /// <returns>The choices, or none when the file does not take part.</returns>
    internal static IReadOnlyList<PsxVisibilityGroupDefinition> Build(
        PsxSpiderManShell? shell,
        string fileName,
        PsxMeshFile file)
    {
        if (shell is null || file.IsSuperModel || PsxGeometryHelpers.UsesCombinedPsxCharacterAssembly(file) ||
            file.Objects.Count < 2)
        {
            return [];
        }

        var objectsByMesh = new Dictionary<int, HashSet<int>>();
        for (var objectIndex = 0; objectIndex < file.Objects.Count; objectIndex++)
        {
            var meshIndex = PsxMeshSemantics.GetCharacterMeshIndex(file, objectIndex);
            if (meshIndex < 0)
            {
                return [];
            }

            if (!objectsByMesh.TryGetValue(meshIndex, out var objects))
            {
                objects = [];
                objectsByMesh.Add(meshIndex, objects);
            }

            objects.Add(objectIndex);
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var choices = new List<PsxSpiderManMenuRecord>();
        foreach (var record in shell.MenuRecords.OrderBy(static record => record.Index))
        {
            if (string.Equals(Path.GetFileNameWithoutExtension(record.File), stem, StringComparison.OrdinalIgnoreCase) &&
                choices.TrueForAll(choice => choice.Model != record.Model))
            {
                choices.Add(record);
            }
        }

        // Every choice must draw something and every object must belong to a choice.
        if (choices.Count < 2 ||
            !choices.TrueForAll(choice => objectsByMesh.ContainsKey(choice.Model)) ||
            objectsByMesh.Count != choices.Count)
        {
            return [];
        }

        var setId = $"psx.menu.{stem.ToLowerInvariant()}";
        var definitions = new List<PsxVisibilityGroupDefinition>(choices.Count);
        for (var index = 0; index < choices.Count; index++)
        {
            var record = choices[index];
            definitions.Add(new PsxVisibilityGroupDefinition(
                $"{setId}.{record.Model}",
                record.Label,
                index == 0,
                ModelVisibilityGroupSource.MenuModelChoice,
                $"shell.bin menu record {record.Index} (id {record.Id}): model {record.Model}",
                setId,
                objectsByMesh[record.Model],
                new HashSet<int>())
            {
                ExclusiveSetNeedsOne = true
            });
        }

        return definitions;
    }
}
