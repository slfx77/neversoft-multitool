using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Owned source fields from a complete original frame 0x108 declaration; not a playback admission.</summary>
/// <param name="SourceId">The signed identifier stored before the presence word.</param>
/// <param name="Presence">The exact source presence word; zero omits every following field.</param>
/// <param name="RuntimeValue">The additional signed word, absent when presence is zero; its runtime meaning remains unqualified.</param>
/// <param name="FirstChannels">The first source-ordered channel list.</param>
/// <param name="SecondChannels">The second source-ordered channel list, retained separately.</param>
public sealed record RwFrameAnimationData(int SourceId, int Presence, int? RuntimeValue,
    IReadOnlyList<RwFrameAnimationChannel> FirstChannels, IReadOnlyList<RwFrameAnimationChannel> SecondChannels);

/// <summary>Retains the complete authored channel storage without assigning unproven interpolation or transform semantics.</summary>
/// <param name="NameBytes">Owned name bytes, including any authored terminator; no encoding or truncation is inferred.</param>
/// <param name="Type">The original storage selector, 1 for three components and 2 for four.</param>
/// <param name="ThreeComponentKeys">Unmodified type-1 source float triples; empty for type 2.</param>
/// <param name="FourComponentKeys">Unmodified type-2 source float quadruples; empty for type 1.</param>
/// <param name="Ranges">The complete second key list, preserving its original order and values.</param>
public sealed record RwFrameAnimationChannel(byte[] NameBytes, int Type,
    IReadOnlyList<Vector3> ThreeComponentKeys, IReadOnlyList<Vector4> FourComponentKeys,
    IReadOnlyList<RwFrameAnimationRange> Ranges);

/// <summary>One source record read as two signed words and a float; interpolation semantics remain unqualified.</summary>
/// <param name="FirstValue">The first unmodified signed source word.</param>
/// <param name="SecondValue">The second unmodified signed source word.</param>
/// <param name="Scalar">The unmodified source float; no time unit is assumed.</param>
public readonly record struct RwFrameAnimationRange(int FirstValue, int SecondValue, float Scalar);
