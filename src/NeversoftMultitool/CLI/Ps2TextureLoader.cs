using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.SceneTex;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Shared utilities for loading PS2 TEX files into texture caches.
///     Used by both Ps2SceneCommand and Ps2GeomCommand.
/// </summary>
internal static class Ps2TextureLoader
{
    /// <summary>
    ///     Builds a combined texture cache from an explicit TEX path or by scanning
    ///     from the common root directory of all input files.
    /// </summary>
    public static Dictionary<uint, Ps2Texture> BuildTextureCache(
        List<string> inputFiles, string? texPath, bool verbose)
    {
        var cache = new Dictionary<uint, Ps2Texture>();
        var parsedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (texPath != null)
        {
            var texFiles = GetTexFiles(texPath);
            foreach (var tf in texFiles)
            {
                ParseTexIntoCache(tf, cache, parsedFiles, verbose);
            }

            return cache;
        }

        var commonRoot = CompanionSearch.GetCommonRoot(inputFiles);
        if (commonRoot != null)
        {
            var texFiles = CompanionSearch.FindAllByExtension(
                commonRoot, [".tex.ps2", ".tex", ".img.ps2", ".stex"]);
            foreach (var tf in texFiles)
            {
                ParseTexIntoCache(tf, cache, parsedFiles, verbose);
            }
        }

        return cache;
    }

    public static void ParseTexIntoCache(string texFile,
        Dictionary<uint, Ps2Texture> cache, HashSet<string> parsedFiles, bool verbose)
    {
        if (!parsedFiles.Add(texFile))
        {
            return;
        }

        try
        {
            var result = ParseTextureFile(texFile);
            if (!result.Success)
            {
                return;
            }

            foreach (var tex in result.Textures)
            {
                if (tex.Pixels != null)
                {
                    cache.TryAdd(tex.Checksum, tex);
                }
            }
        }
        catch (Exception ex)
        {
            if (verbose)
            {
                AnsiConsole.MarkupLine(
                    $"  TEX {Path.GetFileName(texFile)}: [yellow]{ex.Message.EscapeMarkup()}[/]");
            }
        }
    }

    public static List<string> GetTexFiles(string path)
    {
        return ZoneTextureProviderBuilder.GetTexFiles(path);
    }

    private static Ps2TexResult ParseTextureFile(string texFile)
    {
        var result = Ps2TexFile.Parse(texFile);
        if (!result.Success)
        {
            result = ThawSceneTexFile.Parse(texFile);
        }

        if (!result.Success)
        {
            result = ThawSceneTexFile.ParsePermissive(texFile);
        }

        return result;
    }
}
