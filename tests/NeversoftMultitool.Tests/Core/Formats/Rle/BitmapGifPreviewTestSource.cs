using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Tests.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Supplies a GIF route while reusing the existing source fixture's read and disposal observations.</summary>
/// <param name="observed">The synthetic bytes and existing cursor observations; ownership stays with the test.</param>
/// <param name="entryName">The exact extension presented to the bitmap adapter.</param>
/// <param name="openRead">Optional cursor instrumentation; the adapter owns and disposes the returned stream.</param>
internal sealed class BitmapGifPreviewTestSource(TextureBrowserThumbnailFixture.Source observed,
    string entryName = "animation.gif", Func<CancellationToken, Stream>? openRead = null) : AssetSource
{
    /// <inheritdoc />
    public override string DisplayName => "archive.wad::" + entryName;

    /// <inheritdoc />
    public override string EntryName => entryName;

    /// <inheritdoc />
    public override byte[] ReadBytes() => observed.ReadBytes();

    /// <inheritdoc />
    public override Stream OpenRead(CancellationToken cancellationToken = default) =>
        openRead is null ? observed.OpenRead(cancellationToken) : openRead(cancellationToken);

    /// <inheritdoc />
    public override bool CompanionExists(string nameWithExtension) => observed.CompanionExists(nameWithExtension);

    /// <inheritdoc />
    public override byte[]? TryReadCompanion(string nameWithExtension) => observed.TryReadCompanion(nameWithExtension);

    /// <inheritdoc />
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => observed.TryReadCompanion(stem, extensions, subdirs);
}
