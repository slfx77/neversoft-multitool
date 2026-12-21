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
    ///     Whether the level's trigger script loads <see cref="File" /> into an environment region, the region pair
    ///     every build passes to both surface-effect routines (<see cref="PsxEnvironmentSpool" />).
    /// </summary>
    internal bool SpooledAsEnvironment { get; init; }

    /// <summary>
    ///     The engine facts of the game's executable the document was written with: the wibble sine gate and whether
    ///     static items took the default light. Adapters that read <see cref="File" /> again use it to agree with the
    ///     writer.
    /// </summary>
    internal PsxEngineProfile EngineProfile { get; init; } = PsxEngineProfile.Unknown;

    /// <summary>Whether the recorded ordering inputs belong to the verified N-Gage engine rather than a PS1 executable.</summary>
    internal bool IsNgageOrdering { get; init; }

    /// <summary>Verified N-Gage model-only spool regions; their raw bank entries are resources.</summary>
    internal IReadOnlySet<string> NgageResourceOnlyRegions { get; init; } = new HashSet<string>();

    /// <summary>
    ///     The main-menu and character-viewer tables of the Spider-Man shell.bin beside the file, read once for the
    ///     import, or null when there is no such file, it holds neither table, or no table can apply to the file
    ///     (<see cref="PsxSpiderManShell.TryReadFor" />).
    /// </summary>
    internal PsxSpiderManShell? SpiderManShell { get; init; }

    /// <summary>
    ///     The objects of a character the writer left out of the document
    ///     (<see cref="PsxCharacterUndrawnObjects.Find" />): parts hidden by the visibility choices, spline controller
    ///     boxes and, without a clip, the tip a clip places. Empty for a file that is not emitted as one character.
    /// </summary>
    internal IReadOnlySet<int> UndrawnObjectIndices { get; init; } = new HashSet<int>();

    /// <summary>
    ///     Which writer call, object and placement emitted each node, filled while the document is written. Empty for
    ///     a character assembly and for documents not built by the PS1 parse.
    /// </summary>
    internal PsxNodeMembership NodeMembership { get; init; } = new();

    /// <summary>
    ///     The ordering-table inputs of every face each PS1 primitive draws, filled while the document is written when
    ///     the build's ordering facts were read (<see cref="PsxEngineProfile.OrderingTable" />), with the level's
    ///     globals once its trigger script is read. Empty for a character assembly and for an unread build.
    /// </summary>
    internal PsxOrderingFaceTable OrderingFaces { get; init; } = new();

    /// <summary>
    ///     Which triangles of each PS1 primitive are the two halves of one quad, filled while the document is written
    ///     (<see cref="PsxPacketQuadTable" />). The N-Gage level route reads it to draw a quad as one polygon.
    /// </summary>
    internal PsxPacketQuadTable PacketQuads { get; init; } = new();

    /// <summary>
    ///     Which library each texture of the document was decoded from, filled while the document is written
    ///     (<see cref="PsxTextureOriginTable" />). The N-Gage level route reads each texture's CLUT and texels
    ///     again to tell which colour keys the port's fast path draws as the decoder does.
    /// </summary>
    internal PsxTextureOriginTable TextureOrigins { get; init; } = new();
}
