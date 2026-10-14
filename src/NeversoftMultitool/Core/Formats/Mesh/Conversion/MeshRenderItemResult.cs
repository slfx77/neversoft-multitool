namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Confirmed render accounting without retaining GLB, image, source or renderer state.</summary>
/// <param name="OutputPaths">Independent read-only paths in publication order, including writes before later failure.</param>
/// <param name="Error">The original item failure, or null after the complete render adapter returns.</param>
internal sealed record MeshRenderItemResult(IReadOnlyList<string> OutputPaths, Exception? Error)
{
    /// <summary>Whether the complete item returned with at least one confirmed output.</summary>
    internal bool Succeeded => Error is null && OutputPaths.Count > 0;
}
