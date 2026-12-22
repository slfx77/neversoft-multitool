// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads the node flags applied by THAW's offline career reset.</summary>
internal static class Ps2WorldzoneStoryDefaults
{
    private const string ChapterScript = "scripts/game/menu/chapter_info.qb.ps2";

    internal static IReadOnlySet<uint>? TryRead(AssetSource worldzone, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(worldzone);
        token.ThrowIfCancellationRequested();
        if (worldzone.EntryName.EndsWith("_net.pak.ps2", StringComparison.OrdinalIgnoreCase) ||
            worldzone.EntryName.EndsWith("_net.pak.wpc", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var file = Ps2WorldzoneGameScripts.TryRead(worldzone, ChapterScript, token);
        return file is null ? null : ReadInitializer(file, token);
    }

    internal static HashSet<uint>? ReadInitializer(QbFile file, CancellationToken token) =>
        QbStoryNodeFlags.ReadInitializer(file, token)?
            .Where(static flag => flag.Value).Select(static flag => flag.Key).ToHashSet();
}
