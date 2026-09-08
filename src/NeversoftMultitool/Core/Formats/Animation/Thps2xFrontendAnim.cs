namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     THPS2X frontend <c>Anm\0</c> timeline document. This is a UI format,
///     unrelated to the skeletal SKA animation family.
/// </summary>
internal sealed class Thps2XFrontendAnim
{
    public required uint Version { get; init; }
    public required float Duration { get; init; }
    public required Thps2XFrontendAnimNode[] Roots { get; init; }
    public required int SerializedSize { get; init; }
    public required int NodeCount { get; init; }
    public required int KeyCount { get; init; }
}
