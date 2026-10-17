namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Optionally renders bounded original-layer regions without preparing a complete level image.</summary>
/// <remarks>Layer coordinates are independent pixel frames. Implementations do not infer alignment between art,
/// collision or diagnostic layers, and must permit concurrent requests with separate borrowed destinations.</remarks>
public interface ILevel2DRegionSource : ILevel2DSource
{
    /// <summary>Gets the original dimensions only for a layer supporting direct regional rendering.</summary>
    /// <param name="layer">The exact requested source layer.</param>
    /// <param name="width">Its positive pixel width on success; zero when unsupported.</param>
    /// <param name="height">Its positive pixel height on success; zero when unsupported.</param>
    /// <returns>True only when this exact layer supports the regional route.</returns>
    bool TryGetLayerSize(Level2DLayer layer, out int width, out int height);

    /// <summary>Renders one packed RGBA8 rectangle and clears pixels beyond the image's right and bottom edges.</summary>
    /// <param name="layer">The exact regional layer; other layers retain the whole-image route.</param>
    /// <param name="left">Nonnegative pixel X of the requested rectangle.</param>
    /// <param name="top">Nonnegative pixel Y of the requested rectangle.</param>
    /// <param name="width">Positive requested width, also defining the packed destination row stride.</param>
    /// <param name="height">Positive requested height, including any bottom padding.</param>
    /// <param name="destination">Exactly width times height times four writable bytes borrowed until return.</param>
    /// <param name="token">Cancels preparation, clearing and decoding; partial pixels must not be published.</param>
    /// <exception cref="ArgumentException">The layer is unsupported or the exact packed byte extent is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is negative, an extent is nonpositive, or an edge overflows.</exception>
    /// <exception cref="OperationCanceledException">The original source or request is canceled.</exception>
    /// <remarks>Output is straight-alpha RGBA8. Padding is transparent black; a wholly outside rectangle clears its
    /// entire destination. No input or destination is retained, and this method must not crop a full-image render.</remarks>
    void RenderRegion(Level2DLayer layer, int left, int top, int width, int height, Memory<byte> destination,
        CancellationToken token = default);
}
