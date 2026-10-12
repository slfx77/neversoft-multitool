using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Registers and executes the existing bitmap converter without owning sources or changing codec admission.</summary>
internal static class BitmapConversionOperations
{
    /// <summary>The stable executable identifier shared by the GUI, CLI and capability report.</summary>
    internal const string ConvertId = "bitmap.convert";

    /// <summary>Registers one portable bitmap operation without inspecting inputs or probing machine capabilities.</summary>
    /// <param name="registry">The application registry which receives the unchanged conversion implementation.</param>
    /// <exception cref="ArgumentNullException">The registry is null.</exception>
    /// <exception cref="ArgumentException">The operation identifier is already registered.</exception>
    internal static void Register(CapabilityRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register<BitmapConversionRequest, BitmapConversionOutcome>(
            new OperationCapability(ConvertId, "Bitmap.Convert", ["image"], ["windows", "linux", "macos"], []),
            new BitmapConversionOperation());
    }

    /// <summary>Executes the registered converter from the existing synchronous CLI worker boundary.</summary>
    /// <param name="request">The original source, interpretation, destination and explicit caller failure policy.</param>
    /// <param name="cancellationToken">The original caller token.</param>
    /// <returns>Scalar metadata and unchanged output accounting, without retaining decoded pixels.</returns>
    /// <remarks>Call only from synchronous CLI or background workers, not the native UI thread.</remarks>
    internal static BitmapConversionOutcome Execute(BitmapConversionRequest request,
        CancellationToken cancellationToken = default)
        => ExecuteAsync(request, cancellationToken).GetAwaiter().GetResult();

    /// <summary>Uses the same single registered handler for an admitted GUI worker request.</summary>
    /// <param name="request">The borrowed source and captured output and failure policy.</param>
    /// <param name="cancellationToken">The admitted job token forwarded unchanged to the converter.</param>
    /// <returns>The converter's scalar result or its original propagated failure.</returns>
    internal static Task<BitmapConversionOutcome> ExecuteAsync(BitmapConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        var registry = new CapabilityRegistry();
        Register(registry);
        return registry.ExecuteAsync<BitmapConversionRequest, BitmapConversionOutcome>(ConvertId, request,
            cancellationToken);
    }
}
