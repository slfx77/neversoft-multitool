// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     Lists what a container file holds, such as the textures of a PSX or the samples of a sound bank, so Files can
///     enter the file like a folder. The code that reads a format lives with that format; this is only the door.
/// </summary>
/// <remarks>
///     <see cref="Claims" /> runs while a source is listed, on a worker, for every file name: it reads no bytes.
///     <see cref="List" /> runs on a worker when the person activates a claimed file.
/// </remarks>
internal interface IBrowseMemberProvider
{
    /// <summary>Whether this provider lists the members of a file, judged by its name and media alone.</summary>
    /// <param name="fileName">The file's name, without its folder.</param>
    /// <param name="media">The media the name rules claim for it.</param>
    /// <returns>True when activating the file asks this provider for its members.</returns>
    bool Claims(string fileName, BrowseMedia media);

    /// <summary>Reads the container and lists its members in the order they are shown.</summary>
    /// <param name="request">The container, its bytes, and the lifetime that keeps what the listing opens.</param>
    /// <param name="cancellationToken">Stops the listing when a newer activation or a closing source replaces it.</param>
    /// <returns>
    ///     The members. Fewer than two means the file is not entered: it stays the file it was and previews as
    ///     before.
    /// </returns>
    /// <remarks>
    ///     Anything the members keep open (a parsed bank) is registered on <see cref="BrowseMemberRequest.Lifetime" />
    ///     before this returns; the scan of that lifetime is completed afterwards, and the tree retires it. An
    ///     exception marks the file as failed with the exception's text.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    IReadOnlyList<BrowseMemberRow> List(BrowseMemberRequest request, CancellationToken cancellationToken);
}
