namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record PsxVisibilitySelection(
    IReadOnlyList<ModelVisibilityGroup> Groups,
    IReadOnlySet<int> HiddenObjectIndices)
{
    internal static PsxVisibilitySelection Empty { get; } = new([], new HashSet<int>());

    internal IReadOnlyList<PsxVisibilityGroupDefinition> Definitions { get; init; } = [];

    /// <summary>Whether the visibility choices partition the file into independently emitted rigid menu models.</summary>
    internal bool HasOnlyMenuModels => Definitions.Count > 0 &&
        Definitions.All(static group => group.Source == ModelVisibilityGroupSource.MenuModelChoice);

    /// <summary>Binds each menu choice to the object nodes the ordinary rigid writer emitted for it.</summary>
    internal void AttachMenuModelNodes(ModelDocument document, PsxNodeMembership membership)
    {
        for (var index = 0; index < Definitions.Count; index++)
        {
            var objects = Definitions[index].VisibleWhenEnabledObjectIndices;
            var nodes = membership.Ranges
                .Where(range => range.Pass == PsxNodePass.Geometry && range.ObjectIndex is { } item && objects.Contains(item))
                .SelectMany(static range => Enumerable.Range(range.FirstNode, range.EndNode - range.FirstNode))
                .ToArray();
            document.VisibilityGroups[index] = Groups[index] with { MemberNodeIndices = nodes };
        }
    }
}
