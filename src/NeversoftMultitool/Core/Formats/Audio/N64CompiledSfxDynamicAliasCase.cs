namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     One exhaustive branch of a dynamic alias lookup. A target of
///     the map's <c>ExplicitNoTargetRaw</c> value is an explicit no-target
///     return, not an unknown.
/// </summary>
public sealed record N64CompiledSfxDynamicAliasCase(
    string Condition,
    uint? CompiledTargetRaw);
