namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseClip(
    int Offset,
    int EncodedLength,
    string Sha256,
    int Flags,
    int Mode,
    int KeyCount,
    int DurationUnits50Ms,
    int DefaultDurationMilliseconds,
    int DisplacementXBytes,
    int DisplacementYBytes,
    int DisplacementXUnits10,
    int DisplacementYUnits10,
    int HeaderBytes,
    string HeaderHex,
    bool NonmonotonicPhases,
    bool UnverifiedPhaseMode,
    IReadOnlyList<P8PoseKey> Keys);
