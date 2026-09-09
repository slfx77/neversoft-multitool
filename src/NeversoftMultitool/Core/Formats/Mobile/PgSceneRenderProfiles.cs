namespace NeversoftMultitool.Core.Formats.Mobile;

// Generated source distinctions from the all-class, whole-renderer audit.
// Raster comparison must pass independently before the CLI enables a profile.
internal static class PgSceneRenderProfiles
{
    private static readonly string[] NokiaOriginals =
    [
        "983ce532967e286b4033ce85abd0759aaf9c3ed0f344131a2b8ef0ab7b968502",
        "9e539a05fb9bdf42493999233512379533dab94f4ae44edf3cbec5cc09cd55b8",
        "a08bf7239ee46f792eb0a742604f873f09f89a289fb61816ac490b7a00d0ef89",
        "cafef51319507a9f67542c00ed4f7953f77fc977e500ee269f724907c85db161",
        "cfd3cd493d4591d0948e08cb6337c5cfd99b3db0572035d8a54458f1be7fbf27"
    ];

    private static readonly string[] ClippedOriginals =
    [
        "1abd46146a3b67afcb4d8dd0ca327be5c7234bd8b3dbbefaccb0d557f3f9a647",
        "a160adb770b94afdb7c0f6c74ef54b8aa520901524b970931bf2155bd0c0c321"
    ];

    private static readonly string[] RepairedOriginals =
    [
        "0d805183aa389a5d29b74a6e4aa162d49542aaf7925abbbd3cc835b612a11d13"
    ];

    internal static PgSceneRenderProfile ForOriginal(PgSceneSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.IsKnownOriginalPackage)
        {
            throw new InvalidDataException("PG scene: Native views require an audited original package.");
        }

        var profile = source.Profile;
        var imageRenderer = profile.CachePointChains switch
        {
            true => "cached-images",
            _ when NokiaOriginals.Contains(source.PackageSha256, StringComparer.Ordinal) => "com/nokia/mid/ui/DirectGraphics",
            _ => "javax/microedition/lcdui/Graphics"
        };
        return new PgSceneRenderProfile(profile.ViewportWidth, profile.ViewportHeight, profile.Projection,
            profile.CachePointChains ? "cached-indexed-triangles" : "direct-triangles",
            imageRenderer,
            ClippedOriginals.Contains(source.PackageSha256, StringComparer.Ordinal),
            RepairedOriginals.Contains(source.PackageSha256, StringComparer.Ordinal));
    }
}
