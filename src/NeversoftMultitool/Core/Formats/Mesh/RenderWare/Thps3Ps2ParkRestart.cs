// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>A single-player startup restart, in the level node's original coordinates and Euler angles.</summary>
public sealed record Thps3Ps2ParkRestart(string Name, uint NameChecksum, Vector3 Position, Vector3 AnglesRadians)
{
    /// <summary>The checksum of the script that runs when the skater starts here, or null when the node names none.</summary>
    internal uint? TriggerScript { get; init; }

    private static readonly uint Restart = Key.HashLower("Restart");
    private static readonly uint PlayerOne = Key.HashLower("Player1");

    internal static QbFile ParseScript(AssetSource source, CancellationToken token) =>
        ScriptAssetParser.ParseQb(source, token);

    internal static Thps3Ps2ParkRestart? Read(QbFile? file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (file is null || file.Tokens.Count == 0 || file.Tokens[^1].Type != QbTokenType.EndOfFile)
        {
            return null;
        }
        try
        {
            var script = new Thps3ProQb(file, token);
            var nodes = script.RequireGlobal("NodeArray");
            Thps3Ps2ParkRestart? found = null;
            foreach (var node in nodes.Elements())
            {
                token.ThrowIfCancellationRequested();
                if (node.Field("Class")?.Key != Restart || !node.Flag("CreatedAtStart") ||
                    node.Field("restart_types") is not { } types || !types.Elements().Any(item => item.Key == PlayerOne))
                {
                    continue;
                }
                if (found is not null)
                {
                    return null;
                }
                var name = node.Require("Name");
                var position = node.Require("Position").Vector;
                var angles = node.Require("Angles").Vector;
                if (!IsFinite(position) || !IsFinite(angles))
                {
                    return null;
                }
                found = new Thps3Ps2ParkRestart(name.Name, name.Key, position, angles)
                {
                    TriggerScript = node.Field("TriggerScript") is { Kind: QbTokenType.Name } trigger ? trigger.Key : null
                };
            }
            return found;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    internal static Thps3Ps2ParkRestart? ReadExpanded(Thps3Ps2LevelManifest.Resolved level, CancellationToken token) =>
        Read(ReadExpandedScript(level, token), token);

    /// <summary>Reads the one optional expanded node script for reuse by restart and prop consumers.</summary>
    /// <exception cref="OperationCanceledException">The caller cancelled discovery or parsing.</exception>
    internal static QbFile? ReadExpandedScript(Thps3Ps2LevelManifest.Resolved level, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (level.ManifestEntry.NodeArrayAssetPath is not { } member ||
                Thps3Ps2ParkPaths.DataForAsset(level.ManifestPath) is not { } data ||
                Thps3Ps2ParkPaths.DirectoryChild(data, "pre") is not { } pre)
            {
                return null;
            }
            var source = FindExpandedNodeScript(pre, member, token);
            var script = source is null ? null : ParseScript(source, token);
            return script is { Tokens.Count: > 0 } && script.Tokens[^1].Type == QbTokenType.EndOfFile ? script : null;
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return null;
        }
    }

    /// <summary>Locates one exact node member across the selected installation's expanded PRE directories without parsing it.</summary>
    /// <exception cref="OperationCanceledException">The caller cancelled discovery.</exception>
    internal static FileSystemAssetSource? FindExpandedNodeScript(string preRoot, string nodeMemberPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var directory = new DirectoryInfo(preRoot);
            if (!Thps3Ps2ParkPaths.Same(directory.Name, "pre") ||
                !Thps3Ps2ParkPaths.Same(directory.Parent?.Name, "SKATE3"))
            {
                return null;
            }
            string? path = null;
            var packages = directory.EnumerateDirectories().ToArray();
            foreach (var package in packages)
            {
                token.ThrowIfCancellationRequested();
                if ((package.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    FileSystemAssetSource.FindRelativeFile(package.FullName, nodeMemberPath) is not { } candidate)
                {
                    continue;
                }
                if (path is not null || packages.Count(other => Thps3Ps2ParkPaths.Same(other.Name, package.Name)) != 1)
                {
                    return null;
                }
                path = candidate;
            }
            return path is null ? null : new FileSystemAssetSource(path);
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return null;
        }
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
