// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using Step = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3Ps2ScriptWalk.Step;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     The animations that a THPS3 model loads: the LoadAnim lines of its script animload_name, and of the scripts that it calls,
///     as many people share one set.
/// </summary>
internal static class Thps3Ps2LevelAnims
{
    private static readonly uint LoadAnim = QbChecksum.HashLower("LoadAnim");
    private static readonly uint Name = QbChecksum.HashLower("name");
    private static readonly uint Description = QbChecksum.HashLower("descChecksum");
    private static readonly uint Idle = QbChecksum.HashLower("Idle");

    /// <summary>Reads a model's animations, in the order it loads them.</summary>
    /// <param name="level">The level's own script.</param>
    /// <param name="scripts">The global scripts the game loads.</param>
    /// <param name="model">The model's name.</param>
    /// <param name="token">Cancels the reading.</param>
    internal static IReadOnlyList<Clip> Read(Thps3ProQb level, IReadOnlyList<Thps3ProQb> scripts, string model,
        CancellationToken token)
    {
        var loaded = new List<Clip>();
        Thps3Ps2ScriptWalk.Walk(level, scripts, QbChecksum.HashLower("animload_" + model), line =>
        {
            if (line[0].NameChecksum != LoadAnim)
            {
                return Step.Follow;
            }

            string? path = null;
            uint? description = null;
            for (var i = 1; i + 2 < line.Length; i++)
            {
                if (line[i].Type != QbTokenType.Name || line[i + 1].Type != QbTokenType.Equals)
                {
                    continue;
                }

                if (line[i].NameChecksum == Name && line[i + 2] is { Type: QbTokenType.String, StringValue: { Length: > 0 } text })
                {
                    path = text.Replace('\\', '/');
                }
                else if (line[i].NameChecksum == Description && line[i + 2].Type == QbTokenType.Name)
                {
                    description = line[i + 2].NameChecksum;
                }
            }

            if (path is not null)
            {
                loaded.Add(new Clip(path, description));
            }

            return Step.Next;
        }, token);
        return loaded;
    }

    /// <summary>
    ///     Puts the animations in the order to try them: the one the script plays, then the one the model falls back to, Idle, then
    ///     those whose file ends so (the crowds' CrowdIdle), then the rest in the order they load.
    /// </summary>
    /// <param name="loaded">The animations, in the order the model loads them.</param>
    /// <param name="plays">The name of the one the script plays, or null.</param>
    /// <returns>Their files' paths in the game's files, with forward slashes.</returns>
    internal static IReadOnlyList<string> Order(IReadOnlyList<Clip> loaded, uint? plays) =>
    [
        .. loaded.Where(clip => plays is not null && clip.Description == plays).Select(static clip => clip.Path),
        .. loaded.Where(static clip => clip.Description == Idle).Select(static clip => clip.Path),
        .. loaded.Where(static clip => clip.Description != Idle && EndsInIdle(clip.Path)).Select(static clip => clip.Path),
        .. loaded.Where(static clip => clip.Description != Idle && !EndsInIdle(clip.Path)).Select(static clip => clip.Path)
    ];

    private static bool EndsInIdle(string path) =>
        Path.GetFileNameWithoutExtension(path).EndsWith("Idle", StringComparison.OrdinalIgnoreCase);

    /// <summary>One animation that a model loads.</summary>
    /// <param name="Path">Its file in the game's files, with forward slashes.</param>
    /// <param name="Description">The name the scripts play it by, or null.</param>
    internal readonly record struct Clip(string Path, uint? Description);
}
