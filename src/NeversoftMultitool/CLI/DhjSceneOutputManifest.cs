namespace NeversoftMultitool.CLI;

internal sealed record DhjSceneOutputManifest(
    string File,
    string Sha256,
    int Bytes,
    int SubmittedTriangles,
    int ExportTriangles);
