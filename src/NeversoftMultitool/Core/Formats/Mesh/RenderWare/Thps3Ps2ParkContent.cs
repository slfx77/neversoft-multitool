// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Confirms byte identity before a proven same-install direct BSP counterpart becomes a gallery component.</summary>
internal static class Thps3Ps2ParkContent
{
    /// <summary>Compares complete lengths and bytes without copying either BSP or owning its source.</summary>
    /// <param name="selected">The named park's retained runtime main or sky.</param>
    /// <param name="direct">Its exact same-install authored-path counterpart, resolved separately by the catalog.</param>
    /// <param name="token">Cancels opening and each bounded comparison step.</param>
    /// <returns>True only after equal complete contents and clean retirement of both read cursors.</returns>
    /// <remarks>The caller retains both source owners. Work is linear in compared bytes with 8 KiB stack scratch.</remarks>
    /// <exception cref="OperationCanceledException">The comparison was canceled.</exception>
    /// <exception cref="IOException">Opening, reading or retiring a cursor failed.</exception>
    internal static bool Matches(AssetSource selected, AssetSource direct, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var original = selected.OpenRead(token);
        using var duplicate = direct.OpenRead(token);
        var remaining = original.Length;
        if (remaining != duplicate.Length)
        {
            return false;
        }
        Span<byte> originalBytes = stackalloc byte[4096];
        Span<byte> duplicateBytes = stackalloc byte[4096];
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = (int)Math.Min(originalBytes.Length, remaining);
            original.ReadExactly(originalBytes[..count]);
            duplicate.ReadExactly(duplicateBytes[..count]);
            if (!originalBytes[..count].SequenceEqual(duplicateBytes[..count]))
            {
                return false;
            }
            remaining -= count;
        }
        token.ThrowIfCancellationRequested();
        return original.ReadByte() == -1 && duplicate.ReadByte() == -1;
    }
}
