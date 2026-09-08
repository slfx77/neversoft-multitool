using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The supplied N-Gage revision never registers a background object. Its large
///     bank meshes must retain their stored placements instead of inheriting the
///     geometric camera-lock fallback used by other PSX scenes. See
///     docs/formats/mobile-ngage-scene.md for the native call/list and raw TRG audit.
/// </summary>
internal static class NgageSceneProfile
{
    private static readonly HashSet<string> TriggerHashes = new(StringComparer.Ordinal)
    {
        "1D332AB9578BAAA7DC06DC78A039225BE45AD3386F5B4BC230E60041D023B1DC", // Burnside
        "5FC931D8CD9B7D8F6ED8336A8E3CE84FFBEF5782D8F8A628437B9AB0C59F952C", // Downhill
        "27C46F60D468005E70C3E3065AD6B55D4CC06C593A8B625ECBDB4BFC91030C09", // Hangar
        "16670BE88B72CED10AD7254F5363EF1B3F416BE4E4C386DC030D4BCC5BA037A7", // Jam
        "FAD67AE3ACD718154E36D056D86E82BAC4AC6B666E0F40269352DCD5506CB581", // Mall
        "DEFAC68E8E67CA0C9DB869F76D8C255AB3C2D8A17627438A6D609E043BC8BD53", // New York
        "9F878D0D0BD1F230AE2868924C2322C7C9135A1BA221FF1B4D21E96A2367963F", // Philadelphia
        "7C20FC360D2290526D434075205212552DF68092684B17132CEA6057C9A875E6", // Roswell
        "6C6AD7632D9DA88797011BA8ABE3F38AB62B5943547FDF3B1BBA0ABC35CE9E98", // San Francisco
        "6FB3391C8F0BC15872C81795170756D40B9F50C395A18457CE3191B647D51848", // School
        "36C18F8F41314C62F3DF9F5EBF9BCD725834C0DE89811B8B0AD5168D6F15B416", // Vans
        "16A5154F114642E37A70713C0B223D0BD861F806D00D062D72DE15616FF1A44B", // Venice
        "9B4E21182E8F3995FDC54392121D08F09914A1CC5A30E3C35FECC0B789BE5AF4" // Warehouse
    };

    internal static bool IsKnownTriggerRevision(ReadOnlySpan<byte> data)
    {
        return TriggerHashes.Contains(Convert.ToHexString(SHA256.HashData(data)));
    }

    internal static bool UsesExplicitSkyBindings(AssetSource source, TrgFile? trigger)
    {
        if (trigger == null || string.IsNullOrEmpty(trigger.FileName))
        {
            return false;
        }

        try
        {
            return source.TryReadCompanion(trigger.FileName) is { } bytes && IsKnownTriggerRevision(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // This optional revision check must not remove the bank layer when
            // a companion becomes unavailable between parsing and assembly.
            return false;
        }
    }
}
