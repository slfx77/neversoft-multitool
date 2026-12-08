// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Resolves the signed ordering-table displacement for a static retail park item.</summary>
/// <remarks>
///     The park preview's subset of <see cref="PsxOrderingBias" />, kept as the WebView's ordering faces were written:
///     a face whose bias is not proven, or whose THPS2 third slot has no item byte, gets no ordering face. The start
///     globals come from the same proof (<see cref="PsxOrderingBias.ReadStartGlobals" />).
/// </remarks>
internal sealed class PsxParkDepthBias
{
    private readonly bool _thps2;
    private readonly short? _first;
    private readonly short? _second;

    private PsxParkDepthBias(bool thps2, short? first, short? second)
    {
        _thps2 = thps2;
        _first = first;
        _second = second;
    }

    internal static PsxParkDepthBias? Create(ThpsPsxLevelCatalog.Entry? park, TrgFile? trigger)
    {
        if (park?.SourceExecutable is not (ThpsPsxLevelCatalog.Thps1ExecutableName or
            ThpsPsxLevelCatalog.Thps2ExecutableName)) return null;
        var thps2 = park.SourceExecutable == ThpsPsxLevelCatalog.Thps2ExecutableName;
        if (trigger is null || !string.Equals(Path.GetFileName(trigger.FileName), park.TriggerFile,
                StringComparison.OrdinalIgnoreCase))
            return new PsxParkDepthBias(thps2, null, null);

        var (first, second) = PsxOrderingBias.ReadStartGlobals(trigger);
        return new PsxParkDepthBias(thps2, first, second);
    }

    internal bool TryGetBias(PsxMeshObject item, ushort faceFlags, out int sourceUnits)
    {
        // THPS1 80087568 checks bit 13 first. THPS2 800965A0 selects a third slot
        // when both bits are set. Its global has no proven static level command.
        var bias = (faceFlags & 0x6000) switch
        {
            0 => 0,
            0x4000 => Resolve(item.SecondDepthBias, _second),
            0x6000 when _thps2 => Resolve(item.ThirdDepthBias, null),
            _ => Resolve(item.FirstDepthBias, _first)
        };
        sourceUnits = bias.GetValueOrDefault();
        return bias.HasValue;
    }

    private static int? Resolve(sbyte itemValue, short? global) => itemValue == 0 ? global : itemValue << 5;
}
