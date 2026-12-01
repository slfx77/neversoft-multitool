using Slfx77.Multitool.Media.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Captures one original GBA clip and its existing viewer or interchange output policy.</summary>
/// <param name="Source">Borrowed model and companion source; the caller retains its leases until execution drains.</param>
/// <param name="FileName">Original model filename used by the parser.</param>
/// <param name="DocumentStem">Original import stem, independent of the chosen output filename.</param>
/// <param name="ClipIndex">Exact selected native clip index.</param>
/// <param name="OutputDirectory">Caller-selected destination, with the original writer's creation policy.</param>
/// <param name="OutputStem">Chosen base stem, or null to retain the parsed document name.</param>
/// <param name="Format">Existing GLB, Blender, or combined interchange output choice.</param>
/// <param name="Intent">Viewer selection skips animationless clips and uses viewer GLB bytes; interchange retains static poses.</param>
/// <param name="BlenderHelperPath">Optional original CLI Blender helper input.</param>
/// <param name="ProtectedSourcePath">Optional physical cartridge to protect against output aliases.</param>
internal sealed record GbaClipExportRequest(
    AssetSource Source, string FileName, string DocumentStem, int ClipIndex,
    string OutputDirectory, string? OutputStem, MeshOutputFormat Format,
    GltfExportIntent Intent, string? BlenderHelperPath = null, string? ProtectedSourcePath = null);
