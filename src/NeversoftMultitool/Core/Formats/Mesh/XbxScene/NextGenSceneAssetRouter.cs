using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     One-pass content router shared by CLI conversion and GUI scanning for the
///     big-endian Xbox 360 / PS3 scene family. It publishes native-skin provenance
///     only when the strict parser succeeds; malformed later skins may remain
///     viewable through the existing rigid recovery reader.
/// </summary>
internal static class NextGenSceneAssetRouter
{
    /// <summary>
    ///     Production AssetSource route. PS3 VRAM is an authored sibling, so an
    ///     archive source must resolve it in the selected entry's exact directory
    ///     rather than through the general archive-wide basename fallback.
    /// </summary>
    internal static NextGenSceneAssetRoute Parse(
        string fileName,
        byte[] data,
        AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Parse(
            GetEntryBasename(fileName),
            data,
            name => source is ArchiveAssetSource archive
                ? archive.TryReadSameDirectoryCompanion(name)
                : source.TryReadCompanion(name));
    }

    internal static NextGenSceneAssetRoute Parse(
        string fileName,
        byte[] data,
        Func<string, byte[]?>? companionReader = null)
    {
        if (!NextGenSceneFile.IsNextGenScene(data))
            throw new InvalidDataException("Not a next-generation Neversoft scene");

        var usesThawLayout = NextGenSceneFile.UsesThawSceneLayout(data);
        if (usesThawLayout && NextGenSceneFile.IsThawXenSkinFileName(fileName))
        {
            return new NextGenSceneAssetRoute(
                NextGenSceneFile.ParseThawXenSkin(fileName, data),
                "Xbox 360 (THAW)",
                IsExactThawXenSkin: true,
                IsExactLaterXenSkin: false,
                IsExactLaterPs3Skin: false);
        }

        if (!usesThawLayout && NextGenSceneFile.IsThawXenSkinFileName(fileName))
        {
            try
            {
                return new NextGenSceneAssetRoute(
                    NextGenSceneFile.ParseLaterXenSkin(fileName, data),
                    "Xbox 360 (Project 8/Proving Ground)",
                    IsExactThawXenSkin: false,
                    IsExactLaterXenSkin: true,
                    IsExactLaterPs3Skin: false);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException
                                       or OverflowException or IndexOutOfRangeException)
            {
                // Continue into the rigid reader. This is intentionally not a
                // native-skin verdict and therefore cannot authorize a later rig.
            }
        }

        var companionName = NextGenSceneFile.GetVramCompanionName(fileName);
        byte[]? vram = null;
        if (companionName != null)
        {
            vram = companionReader?.Invoke(companionName)
                   ?? throw new InvalidDataException(
                       $"PS3 scene VRAM companion '{companionName}' was not found");
        }

        if (!usesThawLayout &&
            NextGenSceneFile.IsLaterPs3SkinFileName(fileName) &&
            vram != null)
        {
            try
            {
                return new NextGenSceneAssetRoute(
                    NextGenSceneFile.ParseLaterPs3Skin(fileName, data, vram),
                    "PS3 (Project 8)",
                    IsExactThawXenSkin: false,
                    IsExactLaterXenSkin: false,
                    IsExactLaterPs3Skin: true);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException
                                       or OverflowException or IndexOutOfRangeException)
            {
                // Preserve the recoverable rigid viewer for malformed P8 skins.
                // PG PS3 still reaches its explicit unreadable-topology refusal.
            }
        }

        return new NextGenSceneAssetRoute(
            NextGenSceneFile.Parse(data, vram),
            fileName.EndsWith(".ps3", StringComparison.OrdinalIgnoreCase)
                ? "PS3 (Project 8/Proving Ground)"
                : usesThawLayout
                    ? "Xbox 360 (THAW)"
                    : "Xbox 360 (Project 8/Proving Ground)",
            IsExactThawXenSkin: false,
            IsExactLaterXenSkin: false,
            IsExactLaterPs3Skin: false);
    }

    private static string GetEntryBasename(string name)
    {
        var normalized = name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? normalized : normalized[(separator + 1)..];
    }
}

internal sealed record NextGenSceneAssetRoute(
    XbxScene Scene,
    string DisplayFormat,
    bool IsExactThawXenSkin,
    bool IsExactLaterXenSkin,
    bool IsExactLaterPs3Skin);
