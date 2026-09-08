namespace NeversoftMultitool.Core.Formats.Mesh.N64;

/// <summary>
///     The exact geometry decision made by <see cref="N64ModelWriter" /> for
///     one document. This is transient conversion state, not exported native
///     metadata: an optional collision/trigger layer must reuse the selected
///     static or animated binding rather than derive a second interpretation.
/// </summary>
internal sealed record N64ActiveGeometryContext(
    N64GeometryBindingPlan Binding,
    float Scale,
    IReadOnlyList<N64PlacedRenderMesh> Placements);
