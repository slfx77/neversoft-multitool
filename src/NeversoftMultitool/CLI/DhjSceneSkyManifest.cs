using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record DhjSceneSkyManifest(
    DhjTrackFile.Binding Binding,
    DhjSceneGeometryWriter.OmittedTriangle[] OmittedCoincidentTriangles);
