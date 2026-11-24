using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Material blend factors used by the ordered THPS3 PS2 skater viewer pass.</summary>
internal static class DffPs2SkinBlend
{
    // Source alpha is taken from the filtered fragment. A fixed factor can range from 0 to 128 in this route.
    internal const uint FragmentAlpha = uint.MaxValue;
    private const string FixedPrefix = "{\"neversoftPs2SkinFixedAlpha\":";

    // GS ALPHA ignores FIX unless selector C chooses it. Preserve all other register bits.
    private const ulong FixByte = 0xFF00000000;

    internal static bool IsSourceOver(ulong alpha) => (alpha & ~FixByte) == 0x44;

    internal static bool IsSourceColor(ulong alpha) => (alpha & ~FixByte) is 0 or 0x0A or 0x1A;

    internal static bool IsFixedOver(ulong alpha) =>
        (alpha & ~FixByte) == 0x64 && (alpha >> 32) <= 128;

    internal static string? MaterialExtras(ulong alpha)
    {
        if (IsSourceOver(alpha))
            return DffPs2SkinSceneAdapter.SourceAlphaDecal;
        return IsFixedOver(alpha) ? FixedPrefix + (alpha >> 32).ToString(CultureInfo.InvariantCulture) + "}" : null;
    }

    internal static bool TryReadFactor(string extras, out uint factor)
    {
        factor = FragmentAlpha;
        if (extras is DffPs2SkinSceneAdapter.SourceAlphaDecal or "{\"neversoftPs2SkinGsAlpha\":\"8000000044\"}") return true;
        return extras.StartsWith(FixedPrefix, StringComparison.Ordinal) && extras.EndsWith('}') &&
            uint.TryParse(extras.AsSpan(FixedPrefix.Length, extras.Length - FixedPrefix.Length - 1),
                NumberStyles.None, CultureInfo.InvariantCulture, out factor) && factor <= 128;
    }
}
