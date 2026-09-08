namespace NeversoftMultitool.Core.Formats.Animation;

internal readonly record struct SkaCompressionTableResolution(
    SkaCompressionTableResolutionKind Kind,
    SkaCompressTable? Table)
{
    internal static SkaCompressionTableResolution Absent =>
        new(SkaCompressionTableResolutionKind.Absent, null);

    internal static SkaCompressionTableResolution InvalidOrAmbiguous =>
        new(SkaCompressionTableResolutionKind.InvalidOrAmbiguous, null);

    internal static SkaCompressionTableResolution Found(SkaCompressTable table)
    {
        return new SkaCompressionTableResolution(SkaCompressionTableResolutionKind.Found, table);
    }
}
