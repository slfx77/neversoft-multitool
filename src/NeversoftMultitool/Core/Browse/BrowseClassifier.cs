// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Rle;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Says what a file is from its name alone; it never reads a file. Media first: every rule that claims the name
///     adds its media, and an archive name makes the node an Archive only when no media rule claims it. Many texture
///     and model names are also archive names (x.img.ps2, PC .dat images, GBA carts), and those must preview as
///     pictures and models rather than as unopened archives.
/// </summary>
/// <remarks>
///     Immutable after construction and safe on any thread, so a tree can be classified on a worker. A member
///     provider only claims a name here; its members are listed when the file is activated.
/// </remarks>
internal sealed class BrowseClassifier
{
    private readonly BrowseNameRule[] _extraRules;
    private readonly IBrowseMemberProvider[] _memberProviders;

    /// <summary>Uses the Core name rules followed by the application's own rules.</summary>
    /// <param name="extraRules">Rules whose code lives in the application, run after the Core rules; null for none.</param>
    /// <param name="memberProviders">
    ///     The providers of container members, asked in order; the first that claims a name lists that file's
    ///     members. Null for none.
    /// </param>
    /// <exception cref="ArgumentException">A rule or provider is null.</exception>
    public BrowseClassifier(IEnumerable<BrowseNameRule>? extraRules = null,
        IEnumerable<IBrowseMemberProvider>? memberProviders = null)
    {
        _extraRules = extraRules?.ToArray() ?? [];
        if (Array.Exists(_extraRules, static rule => rule is null))
        {
            throw new ArgumentException("Name rules cannot be null.", nameof(extraRules));
        }

        _memberProviders = memberProviders?.ToArray() ?? [];
        if (Array.Exists(_memberProviders, static provider => provider is null))
        {
            throw new ArgumentException("Member providers cannot be null.", nameof(memberProviders));
        }
    }

    /// <summary>Classifies one name.</summary>
    /// <param name="fileName">A file name or path; only the last segment is read, and no file is opened.</param>
    /// <returns>The kind, the media every rule claims, and whether the name is an archive name.</returns>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    public BrowseClassification Classify(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var slash = Math.Max(fileName.LastIndexOf('/'), fileName.LastIndexOf('\\'));
        var name = slash < 0 ? fileName : fileName[(slash + 1)..];
        var media = BrowseMedia.None;
        if (MeshTypeDetector.IsWorldzoneCandidate(name))
        {
            media |= BrowseMedia.Level;
        }

        if (MeshTypeDetector.IsMeshCandidate(name) && !MeshTypeDetector.IsObjectDdm(name))
        {
            media |= BrowseMedia.Model;
        }

        if (BitmapFile.IsSupportedExtension(name))
        {
            media |= BrowseMedia.Bitmap;
        }

        if (ScriptAssetParser.IsCandidateLooseFileName(name))
        {
            media |= BrowseMedia.Script;
        }

        foreach (var rule in _extraRules)
        {
            media |= rule(name);
        }

        var archiveName = ArchiveTypeDetector.IsArchiveFile(name);
        var kind = archiveName && media == BrowseMedia.None ? BrowseNodeKind.Archive : BrowseNodeKind.File;
        IBrowseMemberProvider? members = null;
        foreach (var provider in _memberProviders)
        {
            if (provider.Claims(name, media))
            {
                members = provider;
                break;
            }
        }

        return new BrowseClassification(kind, media, archiveName, members);
    }
}
