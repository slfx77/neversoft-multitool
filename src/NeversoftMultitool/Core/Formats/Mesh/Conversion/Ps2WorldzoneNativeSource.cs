using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record Ps2WorldzoneNativeSource(AssetSource Source)
    : ModelNativeSource(ModelSourceKind.Ps2Worldzone)
{
    /// <summary>Reads the original owned PAK directly; never reverses a compatibility export.</summary>
    /// <remarks>The caller keeps Source alive through this call. Returned draws and pixels are detached.</remarks>
    /// <exception cref="OperationCanceledException">Preparation is canceled before publication.</exception>
    /// <exception cref="InvalidDataException">The selected source is not a decodable WorldZone PAK.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Coordinate scale is nonfinite or nonpositive.</exception>
    internal Ps2WorldzonePreparedScene Prepare(WorldzoneTimeOfDay timeOfDay, float coordinateScale,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null, bool includeSkyBackground = false,
        CancellationToken token = default)
        => Ps2WorldzoneNativePreparation.Read(this, timeOfDay, coordinateScale, visibilityOverrides, includeSkyBackground, token);

    /// <summary>Prepares already-read PAK bytes while resolving textures from the same owned source.</summary>
    /// <remarks>The bytes and Source are borrowed only for this synchronous call.</remarks>
    /// <exception cref="ArgumentNullException">The supplied bytes are null.</exception>
    /// <exception cref="OperationCanceledException">Preparation is canceled before publication.</exception>
    /// <exception cref="InvalidDataException">The supplied bytes are not a decodable WorldZone PAK.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Coordinate scale is nonfinite or nonpositive.</exception>
    internal Ps2WorldzonePreparedScene Prepare(byte[] pakBytes, WorldzoneTimeOfDay timeOfDay, float coordinateScale,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null, CancellationToken token = default)
        => Ps2WorldzoneNativePreparation.Read(this, pakBytes, timeOfDay, coordinateScale, visibilityOverrides, false, token);
}
