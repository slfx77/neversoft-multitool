// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool;

/// <summary>
///     Lists the textures of a texture file once and keeps them on its row. This is the Textures view's own
///     listing (its EnsureChildren), in a class Files calls: the member provider when a PSX is entered, and the
///     picture preview when a texture file is selected.
/// </summary>
/// <remarks>
///     Runs on a worker under the caller's lease. Two callers at once both read the file and the list that is stored
///     last stays; the lists are equal.
/// </remarks>
internal static class TextureContainerChildren
{
    /// <summary>Fills <see cref="PsxFileEntry.CachedChildren" /> unless it is filled already.</summary>
    /// <param name="parent">The texture file's row.</param>
    /// <param name="captureInputFailure">
    ///     Receives a failure of a streamed read (standard images, and PVR when given) before it becomes an empty
    ///     list, so the caller can retire what the read left open. Null lists PVR through its plain reader.
    /// </param>
    /// <param name="token">Stops a streamed read; the other formats are read in one piece.</param>
    /// <exception cref="ArgumentNullException">The row is null.</exception>
    /// <exception cref="OperationCanceledException">
    ///     A streamed read with a failure receiver was canceled; the list stays unset, so a later call reads again.
    /// </exception>
    /// <remarks>Any other failure leaves an empty list: the file then shows no textures.</remarks>
    internal static void Ensure(PsxFileEntry parent, Action<Exception>? captureInputFailure = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (parent.CachedChildren != null)
        {
            return;
        }

        try
        {
            var streamed = parent.Format == TextureFileFormat.StandardImage
                           || (parent.Format == TextureFileFormat.Pvr && captureInputFailure is not null);
            var children = streamed
                ? TextureTabTextureOperations.EnumerateSelectedChildren(parent, token)
                : TextureTabTextureOperations.EnumerateChildren(parent);
            if (parent.Format == TextureFileFormat.StandardImage)
            {
                token.ThrowIfCancellationRequested();
            }

            parent.CachedChildren = children;
        }
        catch (OperationCanceledException error) when (
            (parent.Format is TextureFileFormat.Pvr or TextureFileFormat.StandardImage)
            && captureInputFailure is not null && token.IsCancellationRequested)
        {
            captureInputFailure(error);
            throw;
        }
        catch (Exception error)
        {
            if (parent.Format is TextureFileFormat.Pvr or TextureFileFormat.StandardImage)
            {
                captureInputFailure?.Invoke(error);
            }

            parent.CachedChildren = [];
        }
    }
}
