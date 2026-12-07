using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record PsxNativeSource(
    PsxMeshFile File,
    MeshChecksumTextureResolver TextureProvider,
    PshFile? PshFile)
    : ModelNativeSource(ModelSourceKind.Psx)
{
    internal ThpsPsxLevelCatalog.Entry? ThpsPsxLevel { get; init; }
    internal PsxParkDepthBias? ParkDepthBias { get; init; }

    /// <summary>
    ///     The engine facts of the game's executable the document was written with: the wibble sine gate and whether
    ///     static items took the default light. Adapters that read <see cref="File" /> again use it to agree with the
    ///     writer.
    /// </summary>
    internal PsxEngineProfile EngineProfile { get; init; } = PsxEngineProfile.Unknown;
}
