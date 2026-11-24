using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>Retains the exact displayed model until a picker and a render worker transfer it.</summary>
internal sealed class MeshPendingNativeCapture
{
    private MeshNativePngCaptureSource? _source;

    private MeshPendingNativeCapture(MeshNativePngCaptureSource source) => _source = source;

    internal MeshNativePngCaptureSource Take() => Interlocked.Exchange(ref _source, null)
        ?? throw new InvalidOperationException("The native model capture has already been transferred.");

    /// <summary>Retires an unclaimed source if the picker, operation, or queued row is canceled.</summary>
    internal static async Task RunAsync(MeshNativePngCaptureSource source, Func<MeshPendingNativeCapture, Task> run)
    {
        var transfer = new MeshPendingNativeCapture(source);
        Exception? failure = null;
        try { await run(transfer); }
        catch (Exception error) { failure = error; }
        if (transfer._source is { } retained)
            failure = await MeshNativePngRenderer.RetireInputsAsync(new MediaInputOwner(retained), failure);
        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
    }
}
