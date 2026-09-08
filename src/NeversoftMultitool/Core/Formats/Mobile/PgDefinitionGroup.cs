namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgDefinitionGroup(int Layer, int Offset, int End, IReadOnlyList<PgDefinition> Records);
