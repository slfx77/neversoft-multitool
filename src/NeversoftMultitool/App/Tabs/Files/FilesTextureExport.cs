// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool;

/// <summary>
///     One planned Files texture export (<see cref="FilesTextureExtraction" />): the tree, the files whose leases it
///     holds while it runs, and one request per file with the file's bytes, name, format and the relative path the
///     Textures view gave it.
/// </summary>
/// <param name="Tree">The tree the files belong to.</param>
/// <param name="Files">The files, in request order.</param>
/// <param name="Requests">One request per file.</param>
internal sealed record FilesTextureExport(BrowseTree Tree, IReadOnlyList<BrowseNode> Files,
    IReadOnlyList<TextureExtractionRequest> Requests)
{
    /// <summary>
    ///     Makes the requests for a selection's texture files now, while the tree is read. A file of an archive family
    ///     the texture readers cannot borrow is left out.
    /// </summary>
    /// <param name="rows">The texture rows shared with the preview and the tile pictures.</param>
    /// <param name="tree">The tree shown.</param>
    /// <param name="files">The checked texture files (<see cref="FilesChecks.CaptureTextureFiles" />).</param>
    /// <param name="outputDirectory">The output folder captured now.</param>
    /// <param name="options">The Textures section's options captured now.</param>
    /// <returns>The export, or null when no file can be read.</returns>
    /// <remarks>Use on the thread that reads the tree.</remarks>
    internal static FilesTextureExport? Plan(FilesTextureRows rows, BrowseTree tree, IReadOnlyList<BrowseNode> files,
        string outputDirectory, TexturesExtractionOptions options)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(files);
        List<BrowseNode> read = [];
        List<TextureExtractionRequest> requests = [];
        foreach (var file in files)
        {
            if (rows.Get(file, tree) is not { } row)
            {
                continue;
            }

            read.Add(file);
            requests.Add(new TextureExtractionRequest(row.Source, row.FileName, FilesTextureFiles.RelativePath(file),
                row.Format, outputDirectory, options.CreateSubdirectories, options.WriteDds, options.WriteMipAtlas));
        }

        return requests.Count == 0 ? null : new FilesTextureExport(tree, read, requests);
    }

    /// <summary>
    ///     Whether two image outputs would share a name, which the Textures view refuses before any worker starts.
    ///     A GBC cart's catalog is read for its output folder, so call it while the files' leases are held; a cart
    ///     whose catalog cannot be read has no output folder and is left out, and its worker reports it as failed.
    /// </summary>
    /// <returns>True when two outputs collide.</returns>
    internal bool ImageOutputsOverlap() => Requests
        .Where(static request => request.Format is TextureFileFormat.StandardImage
            or TextureFileFormat.InfospaceImages or TextureFileFormat.GbcImages or TextureFileFormat.Thps4J2MeSprites)
        .Select(ImageOutputPath)
        .OfType<string>()
        .GroupBy(static path => path, StringComparer.OrdinalIgnoreCase)
        .Any(static group => group.Count() > 1);

    /// <summary>Where one image request's output lands, each family naming its own, as the Textures view checks it.</summary>
    /// <param name="request">An image-family request.</param>
    /// <returns>The output path or folder, or null for a GBC cart whose catalog cannot be read.</returns>
    private static string? ImageOutputPath(TextureExtractionRequest request)
    {
        var relative = string.IsNullOrEmpty(request.RelativePath) ? request.FileName : request.RelativePath;
        if (request.Format == TextureFileFormat.GbcImages)
        {
            return GbcOutputDirectory(request, relative);
        }

        if (request.Format is TextureFileFormat.InfospaceImages or TextureFileFormat.Thps4J2MeSprites)
        {
            return StandardImagePaths.GetBankDirectory(request.OutputDirectory, relative, request.CreateSubdirectories);
        }

        return StandardImagePaths.GetOutputPath(request.OutputDirectory, relative, request.CreateSubdirectories);
    }

    /// <summary>
    ///     A GBC cart's output folder, named from its catalog. The Textures view's scan kept carts of another size or
    ///     without a catalog off its list; Files lists them by name, so one such cart must not stop the whole export.
    /// </summary>
    /// <param name="request">A GBC image request.</param>
    /// <param name="relative">The request's relative path, or its file name.</param>
    /// <returns>The output folder, or null when the cart's catalog cannot be read.</returns>
    private static string? GbcOutputDirectory(TextureExtractionRequest request, string relative)
    {
        try
        {
            return GbcTextureOutput.GetOutputDirectory(request.OutputDirectory, relative,
                request.CreateSubdirectories, GbcTextureSourceCache.Get(request.Source));
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            return null;
        }
    }
}
