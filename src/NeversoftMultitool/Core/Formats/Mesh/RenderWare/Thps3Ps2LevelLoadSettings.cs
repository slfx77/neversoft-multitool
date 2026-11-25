// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>A literal single-player SetClippingDistances pair, in the original WORLD coordinate units.</summary>
public readonly record struct Thps3Ps2ClipDistances(float Near, float Far);

/// <summary>Literal settings and original node-array ownership from a named world's selected load script.</summary>
internal sealed class Thps3Ps2LevelLoadSettings
{
    private static readonly uint SetClippingDistances = QbChecksum.HashLower("SetClippingDistances");
    private static readonly uint LoadNodeArray = QbChecksum.HashLower("LoadNodeArray");
    private static readonly uint NearKey = QbChecksum.HashLower("near");
    private static readonly uint FarKey = QbChecksum.HashLower("far");
    private bool _unsupportedFlow;
    private bool _sawNodeArray;
    private string? _nodeArray;
    private Thps3Ps2ClipDistances? _clips;

    internal Thps3Ps2ClipDistances? ClipDistances => _unsupportedFlow ? null : _clips;
    internal string? NodeArrayAssetPath => _unsupportedFlow ? null : _nodeArray;
    internal static bool IsCommand(uint key) => key == SetClippingDistances || key == LoadNodeArray;
    internal void RejectControlFlow() => _unsupportedFlow = true;

    internal void ReadCall(List<QbToken> tokens, int command, int end, bool unconditional)
    {
        if (tokens[command].NameChecksum == SetClippingDistances)
        {
            // An unknown condition or dynamic overwrite prevents carrying an earlier value forward.
            _clips = unconditional ? ReadClipDistances(tokens, command + 1, end) : null;
        }
        else
        {
            // Multiple possible node arrays cannot establish a unique owner for a player restart.
            _nodeArray = !_sawNodeArray && unconditional && command + 2 == end
                && tokens[command + 1] is { Type: QbTokenType.String, StringValue: { } name }
                && Thps3Ps2LevelManifest.TryNormalizeAssetPath(name, ".qb", out var path) ? path : null;
            _sawNodeArray = true;
        }
    }

    private static Thps3Ps2ClipDistances? ReadClipDistances(List<QbToken> tokens, int start, int end)
    {
        if (end - start != 6)
        {
            return null;
        }
        float? near = null;
        float? far = null;
        for (var i = start; i < end; i += 3)
        {
            if (tokens[i].Type != QbTokenType.Name || tokens[i + 1].Type != QbTokenType.Equals)
            {
                return null;
            }
            var number = tokens[i + 2];
            var distance = number.Type switch
            {
                QbTokenType.Integer => number.IntValue,
                QbTokenType.Float => number.FloatValue,
                _ => float.NaN
            };
            if (!float.IsFinite(distance) || distance <= 0)
            {
                return null;
            }
            if (tokens[i].NameChecksum == NearKey)
            {
                near = distance;
            }
            else if (tokens[i].NameChecksum == FarKey)
            {
                far = distance;
            }
        }
        return near is { } n && far is { } f && f > n ? new(n, f) : null;
    }
}
