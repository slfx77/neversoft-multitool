using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSkaterPose(
    int SequenceIndex,
    ThawGraphNodeBinding Table,
    int RequestedMilliseconds,
    int PeriodMillisecondsPosition,
    bool PositiveDirection,
    int PeriodMilliseconds,
    int Width,
    int Height,
    IReadOnlyList<ThawSkaterPartDraw> Draws,
    [property: JsonIgnore] byte[] Pixels);
