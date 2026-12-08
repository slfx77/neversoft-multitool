// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>One PS1 file a document was written from, as the game loads it.</summary>
/// <param name="File">The parsed file.</param>
/// <param name="FileName">The name the game loads it under, which decides its region where nothing else does.</param>
/// <param name="Environment">Whether the level's trigger loads it into an environment region.</param>
internal sealed record PsxSurfaceEffectLoad(PsxMeshFile File, string? FileName, bool Environment)
{
    /// <summary>Whether the build runs the file's colour pulses.</summary>
    internal PsxSurfaceEffectRun Pulses(PsxEngineProfile profile, out string? reason) =>
        PsxSurfaceEffectRegions.Pulses(FileName, Environment, profile, out reason);

    /// <summary>Whether the build runs the file's texture wibbles.</summary>
    internal PsxSurfaceEffectRun Wibbles(PsxEngineProfile profile, out string? reason) =>
        PsxSurfaceEffectRegions.Wibbles(FileName, Environment, profile, out reason);
}

/// <summary>
///     The PS1 files one document was written from and which of them each document mesh draws, so each file's pulses
///     and wibbles follow the region the game loads that file into: a level's own geometry, its object bank, another
///     level's sky bank, the items bank and placed traffic are separate regions in the game.
/// </summary>
/// <remarks>
///     The ranges come from <see cref="PsxNativeSource.NodeMembership" />. A mesh no range names (a document the
///     writer recorded nothing for, such as a character assembly) draws the selected file, under the document's name.
/// </remarks>
internal sealed class PsxSurfaceEffectLoads
{
    private readonly Dictionary<int, PsxSurfaceEffectLoad> _byMesh;
    private readonly PsxSurfaceEffectLoad _selected;

    private PsxSurfaceEffectLoads(List<PsxSurfaceEffectLoad> loads, Dictionary<int, PsxSurfaceEffectLoad> byMesh,
        PsxSurfaceEffectLoad selected)
    {
        All = loads;
        _byMesh = byMesh;
        _selected = selected;
    }

    /// <summary>Every loaded file, the selected file first.</summary>
    internal IReadOnlyList<PsxSurfaceEffectLoad> All { get; }

    /// <summary>The file a document mesh draws.</summary>
    /// <param name="meshIndex">The document mesh.</param>
    /// <returns>Its file as the game loads it.</returns>
    internal PsxSurfaceEffectLoad ForMesh(int meshIndex) => _byMesh.GetValueOrDefault(meshIndex, _selected);

    /// <summary>Groups a PS1 document's meshes by the file the writer drew each from.</summary>
    /// <param name="source">The parser's document.</param>
    /// <param name="native">Its PS1 source.</param>
    /// <returns>The loads.</returns>
    internal static PsxSurfaceEffectLoads Create(ModelDocument source, PsxNativeSource native)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(native);
        var selected = new PsxSurfaceEffectLoad(native.File, source.Name, native.SpooledAsEnvironment);
        var loads = new List<PsxSurfaceEffectLoad> { selected };
        var byMesh = new Dictionary<int, PsxSurfaceEffectLoad>();
        foreach (var range in native.NodeMembership.Ranges)
        {
            var load = range.Pass == PsxNodePass.Geometry && ReferenceEquals(range.File, native.File)
                ? selected
                : Find(loads, range);
            for (var node = range.FirstNode; node < range.EndNode && node < source.Nodes.Count; node++)
            {
                if (source.Nodes[node].MeshIndex is { } mesh)
                {
                    byMesh[mesh] = load;
                }
            }
        }

        return new PsxSurfaceEffectLoads(loads, byMesh, selected);
    }

    /// <summary>The corners of every primitive of the meshes that draw one loaded file.</summary>
    /// <param name="source">The parser's document.</param>
    /// <param name="load">The loaded file.</param>
    /// <returns>The corners.</returns>
    internal IEnumerable<ModelVertex> CornersOf(ModelDocument source, PsxSurfaceEffectLoad load) =>
        Enumerable.Range(0, source.Meshes.Count)
            .Where(mesh => ReferenceEquals(ForMesh(mesh), load))
            .SelectMany(mesh => source.Meshes[mesh].Primitives)
            .SelectMany(static primitive => primitive.Vertices);

    private static PsxSurfaceEffectLoad Find(List<PsxSurfaceEffectLoad> loads, PsxNodeRange range)
    {
        foreach (var load in loads)
        {
            if (ReferenceEquals(load.File, range.File) && !load.Environment &&
                string.Equals(load.FileName, range.FileName, StringComparison.OrdinalIgnoreCase))
            {
                return load;
            }
        }

        var added = new PsxSurfaceEffectLoad(range.File, range.FileName, false);
        loads.Add(added);
        return added;
    }
}
