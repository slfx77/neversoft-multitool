namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Classifies only the exact suffixes proven for canonical initial events.
///     Unrecognized or additional bytes remain opaque and unresolved.
/// </summary>
public static class N64SoundToolsFxContinuationResolver
{
    public const string StopAfterFiniteEventClassification =
        "stopAfterFiniteEvent";

    public const string StopUnreachableWhileIndefiniteClassification =
        "stopUnreachableWhileIndefinite";

    public const string InfiniteRepeatClassification = "infiniteRepeat";

    public static N64SoundToolsFxContinuation? Resolve(
        N64SoundToolsFxBank bank,
        N64SoundToolsPointerBank pointerBank,
        N64SoundToolsFxComponent component)
    {
        ArgumentNullException.ThrowIfNull(bank);
        ArgumentNullException.ThrowIfNull(pointerBank);
        ArgumentNullException.ThrowIfNull(component);
        var initialEvent = N64SoundToolsFxInitialEventResolver.Resolve(
            bank, pointerBank, component);
        if (initialEvent == null || initialEvent.ComponentIndex != component.Index)
        {
            return null;
        }

        var data = component.OpaqueData;
        var offset = initialEvent.EndOffset;
        if ((uint)offset > (uint)data.Count)
        {
            return null;
        }

        var remaining = data.Count - offset;
        if (initialEvent.LeadingLoopCountRaw == null &&
            remaining == 1 && data[offset] == 0x80)
        {
            return new N64SoundToolsFxContinuation(
                StopClassification(initialEvent),
                1,
                null,
                null);
        }

        if (initialEvent.LeadingLoopCountRaw == null &&
            remaining == 2 && data[offset] == 0x80 && data[offset + 1] == 0xE2)
        {
            return new N64SoundToolsFxContinuation(
                StopClassification(initialEvent),
                1,
                offset + 1,
                new byte[] { 0xE2 });
        }

        if (remaining == 2 &&
            initialEvent.LeadingLoopCountRaw == 0xFF &&
            data[offset] == 0x96 &&
            data[offset + 1] == 0x80)
        {
            return new N64SoundToolsFxContinuation(
                InfiniteRepeatClassification,
                2,
                null,
                null);
        }

        return null;
    }

    private static string StopClassification(N64SoundToolsFxInitialEvent initialEvent)
    {
        return initialEvent.LengthMode == N64SoundToolsFxInitialEventResolver.IndefiniteLengthMode
            ? StopUnreachableWhileIndefiniteClassification
            : StopAfterFiniteEventClassification;
    }
}
