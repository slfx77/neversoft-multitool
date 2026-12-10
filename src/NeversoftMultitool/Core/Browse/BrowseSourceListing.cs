// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Lists an opened source for a new <see cref="BrowseTree" />, off the calling thread: a folder's files under their
///     folders; an archive opened as the source, entered at once in its own <see cref="ArchiveScope" />; or a plain
///     file opened as the source, as its one entry (B6). A directly opened Wii stream WAD also offers its paired
///     stereo bank.
/// </summary>
internal static class BrowseSourceListing
{
    /// <summary>Lists a folder source while a source lease keeps it open.</summary>
    /// <param name="snapshot">The folder source generation.</param>
    /// <param name="classifier">The name classifier.</param>
    /// <param name="cancellationToken">Stops the listing; the source's retirement stops it as well.</param>
    /// <returns>The listed source, which owns no scope.</returns>
    /// <exception cref="ArgumentNullException">The snapshot or classifier is null.</exception>
    /// <exception cref="InvalidOperationException">The snapshot was already replaced.</exception>
    /// <exception cref="OperationCanceledException">The listing was canceled or the source retired.</exception>
    /// <exception cref="IOException">The folder cannot be listed.</exception>
    public static async Task<Listed> ListFolderAsync(BrowserSnapshot snapshot, BrowseClassifier classifier,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(classifier);
        return await ListEntriesAsync(snapshot, classifier, BrowseClassification.Folder, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Opens the archive opened as the source in a new scope with every archive nested in it, and lists its
    ///     entries; a plain file opened as the source is listed as its one entry.
    /// </summary>
    /// <param name="snapshot">The archive source generation.</param>
    /// <param name="classifier">The name classifier.</param>
    /// <param name="cancellationToken">Stops the listing; the source's retirement stops it as well.</param>
    /// <returns>The listed source; its scope, when there is one, passes to the caller.</returns>
    /// <exception cref="ArgumentNullException">The snapshot or classifier is null.</exception>
    /// <exception cref="InvalidOperationException">The snapshot was already replaced.</exception>
    /// <exception cref="OperationCanceledException">The listing was canceled or the source retired.</exception>
    public static async Task<Listed> ListArchiveAsync(BrowserSnapshot snapshot, BrowseClassifier classifier,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(classifier);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, snapshot.CancellationToken);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
#pragma warning disable CA2000 // The scope takes the lifetime and disposes it when it returns null or throws.
        var lifetime = new ExploreSourceLifetime(snapshot);
#pragma warning restore CA2000
        var scope = await ArchiveScope.OpenSourceArchiveAsync(lifetime, null, token).ConfigureAwait(false);
        if (scope is null)
        {
            return await ListEntriesAsync(snapshot, classifier, BrowseClassification.SourceArchive, token)
                .ConfigureAwait(false);
        }

        try
        {
            return await Task.Run(() => ListScope(snapshot, classifier, scope, token), token).ConfigureAwait(false);
        }
        catch
        {
            await scope.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Holds a source lease while a worker enumerates the source.</summary>
    /// <param name="snapshot">The source generation.</param>
    /// <param name="classifier">The name classifier.</param>
    /// <param name="rootClassification">Folder for a folder source; archive for a file opened as the source.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The listed source.</returns>
    private static async Task<Listed> ListEntriesAsync(BrowserSnapshot snapshot, BrowseClassifier classifier,
        BrowseClassification rootClassification, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, snapshot.CancellationToken);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        await using var lease = snapshot.AcquireLease();
        return await Task.Run(() => EnumerateAsync(snapshot, classifier, rootClassification, token), token)
            .ConfigureAwait(false);
    }

    /// <summary>Enumerates the source once and makes the folders its paths name, sorting each level once.</summary>
    /// <param name="snapshot">The leased source generation.</param>
    /// <param name="classifier">The name classifier.</param>
    /// <param name="rootClassification">The root's classification.</param>
    /// <param name="token">Stops the listing.</param>
    /// <returns>The listed source.</returns>
    private static async Task<Listed> EnumerateAsync(BrowserSnapshot snapshot, BrowseClassifier classifier,
        BrowseClassification rootClassification, CancellationToken token)
    {
        var source = snapshot.Source;
        var root = new BrowseNode(source.DisplayName, string.Empty, rootClassification, null, null,
            new SourceRootOrigin(source.Id));
        var builder = new BrowseLevelBuilder(root, source.PathComparer);
        var directWiiAudio = ClassifyDirectWiiStreamWad(source, classifier, token);
        await foreach (var entry in source.EnumerateAsync(null, token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            var parent = builder.Place(entry.Reference.Path, out var name, out var path);
            var classification = directWiiAudio is { } audio &&
                                 source.PathComparer.Equals(entry.Reference.Path, source.DisplayName)
                ? audio : classifier.Classify(name);
            builder.Add(new BrowseNode(name, path, classification, entry.Length, parent,
                new SourceEntryOrigin(entry.Reference, entry.Provenance)));
        }

        root.AdoptOrderedChildren(builder.Complete(token));
        BrowseLevelNames.NameSource(root, source, token);
        return new Listed(root, builder.Paths, builder.LeafCount, null);
    }

    /// <summary>Makes the root of an archive source and lists the archive's entries below it.</summary>
    /// <param name="snapshot">The archive source generation.</param>
    /// <param name="classifier">The name classifier.</param>
    /// <param name="scope">The source archive's completed scope.</param>
    /// <param name="token">Stops the listing.</param>
    /// <returns>The listed source with its scope.</returns>
    private static Listed ListScope(BrowserSnapshot snapshot, BrowseClassifier classifier, ArchiveScope scope,
        CancellationToken token)
    {
        var source = snapshot.Source;
        var root = new BrowseNode(source.DisplayName, string.Empty, BrowseClassification.SourceArchive, null, null,
            new SourceRootOrigin(source.Id));
        var builder = scope.ListLevel(root, scope.Root, classifier, token);
        if (ClassifyDirectWiiStreamWad(source, classifier, token) is { } audio)
        {
            var wadPath = new Uri(source.Id).LocalPath;
            var reference = new AssetReference(source.Id, source.DisplayName);
            builder.Add(new BrowseNode(source.DisplayName, source.DisplayName, audio, new FileInfo(wadPath).Length,
                root, new SourceEntryOrigin(reference, wadPath)));
        }
        var children = builder.Complete(token);
        if (source is ExploreArchiveSource)
        {
            BrowseLevelNames.NameDiscArchive(new Uri(source.Id).LocalPath, children, token);
        }

        root.AdoptOrderedChildren(children);
        return new Listed(root, builder.Paths, builder.LeafCount, scope);
    }

    /// <summary>Offers the paired stereo catalog when the original Wii stream WAD itself is opened.</summary>
    private static BrowseClassification? ClassifyDirectWiiStreamWad(IAssetSource source, BrowseClassifier classifier,
        CancellationToken token)
    {
        if (source is not ExploreArchiveSource || !ProvingGroundWiiStreamBank.HasWadName(source.DisplayName) ||
            ProvingGroundWiiStreamBank.FindDefaultIndex(new Uri(source.Id).LocalPath, token) is not { } index)
        {
            return null;
        }

        var classification = classifier.Classify(index);
        return (classification.Media & BrowseMedia.Audio) != 0 ? classification : null;
    }

    /// <summary>A listed source, ready for a tree.</summary>
    /// <param name="Root">The root node with its children.</param>
    /// <param name="Paths">Each node's path from the source root, in listed order.</param>
    /// <param name="FileCount">How many entries the source listed.</param>
    /// <param name="Scope">The scope of an archive opened as the source, which the tree takes; or null.</param>
    internal sealed record Listed(
        BrowseNode Root,
        IReadOnlyList<KeyValuePair<string, BrowseNode>> Paths,
        int FileCount,
        ArchiveScope? Scope);
}
