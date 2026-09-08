using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record DhjSceneManifest(
    int SchemaVersion,
    string Format,
    string Source,
    string SourceSha256,
    int SourceBytes,
    IReadOnlyDictionary<string, string> SourceClassSha256,
    string Coordinates,
    string PosePolicy,
    string SkyPolicy,
    string MaterialPolicy,
    DhjTrackFile Track,
    DhjSceneGeometryWriter.ModelSource[] Models,
    DhjSceneGeometryWriter.TextureSource[] Textures,
    DhjSceneGeometryWriter.Instance[] Placements,
    DhjSceneSkyManifest Sky,
    DhjSceneOutputManifest SceneOutput,
    DhjSceneOutputManifest SkyOutput);
