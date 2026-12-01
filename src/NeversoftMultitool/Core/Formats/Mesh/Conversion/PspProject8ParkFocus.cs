// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Frames a Project 8 park using its same-zone collision geometry in the original GE coordinates.</summary>
internal sealed record PspProject8ParkFocus(Bounds3 Bounds, CameraPose? RestartFacing)
{
    internal const string SourceFormat = "Project 8 PSP park";

    internal static PspProject8ParkFocus? Measure(PspRemixParkCatalog.Park park, ModelDocument document, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (park.Game != PspLevelCompositionManifest.Game.Project8 || document.NativeSource is not XbxSceneNativeSource main)
        {
            return null;
        }
        try
        {
            // The network main and its own zone package share a directory with the ordinary park.
            var packageName = Path.ChangeExtension(park.Main.EntryName, ".pak.psp");
            AssetSource? package = park.Main switch
            {
                ArchiveAssetSource member when member.OpenSameDirectoryCompanionSource(packageName) is
                    { Entry: { IsCompressed: false, Size: > 0 } } packed => packed,
                FileSystemAssetSource file when file.FindRelativeCompanionPath(packageName) is { } path =>
                    new FileSystemAssetSource(path),
                _ => null
            };
            if (package is null)
            {
                return null;
            }
            var data = PspRemixParkSources.ReadSmall(package, token);
            if (!CollisionOverlayResolver.TrySelectProject8PspPackageCollision(data, package.EntryName, main.Scene,
                    token, out _, out _, out var bounds) || bounds is null)
            {
                return null;
            }
            // Both Chicago packages have a restart inside the warehouse. Read the role for the selected variant.
            var isChicago = park.LevelStem.Equals("z_ch", StringComparison.OrdinalIgnoreCase) ||
                park.LevelStem.Equals("z_ch_net", StringComparison.OrdinalIgnoreCase);
            var restart = isChicago ? ReadChicagoRestart(data, package.EntryName, bounds, park.IsNetworkVariant, token) : null;
            return new PspProject8ParkFocus(bounds, restart);
        }
        catch (Exception failure) when (PspRemixParkSources.OptionalFailure(failure))
        {
            return null;
        }
    }

    /// <summary>Builds an inspection view from the original restart heading and NMT's worldzone walk eye height.</summary>
    internal CameraFrame? OpeningCamera(float aspect, float elevationDegrees)
    {
        if (RestartFacing is not { } facing)
        {
            return null;
        }
        var pitch = elevationDegrees * (MathF.PI / 180f);
        var forward = facing.Forward * MathF.Cos(pitch) - Vector3.UnitY * MathF.Sin(pitch);
        var pose = CameraPose.FromBasis(facing.Position, forward, facing.Right, Vector3.Cross(facing.Right, forward));
        var radius = Math.Max(Bounds.Radius, 1);
        return new CameraFrame(pose, CameraLens.Perspective(MathF.PI / 3, (float)(radius * .001),
            (float)(radius * 40)), aspect);
    }

    private static CameraPose? ReadChicagoRestart(byte[] data, string packageName, Bounds3 bounds, bool network,
        CancellationToken token)
    {
        const string member = "worlds/worldzones/z_ch/z_ch.qb.psp";
        try
        {
            using var package = ArchiveFileSystem.TryOpen(data, packageName, packageName);
            var matches = package?.Entries.Where(e => e.PakTypeHash == Key.HashLower(".nqb") &&
                e.PakAssetChecksum == Key.HashLower(@"worlds\worldzones\z_ch\z_ch.qb")).Take(2).ToArray();
            if (package is null || matches is not [{ InCompanion: false, Size: >= 28 } nodes] ||
                !nodes.FullName.Replace('\\', '/').Equals(member, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            using var stream = package.OpenRead(nodes, token);
            if (!PspLevelCompositionManifest.HasSectionedEnvelope(stream, token))
            {
                return null;
            }
            var scripts = new Thps3ProQb(QbFile.Parse(stream, member, token), token);
            var role = Key.HashLower(network ? "Generic" : "Player1");
            var multiplayer = Key.HashLower("Multiplayer");
            CameraPose? facing = null;
            foreach (var node in scripts.RequireGlobal("z_ch_NodeArray").Elements())
            {
                token.ThrowIfCancellationRequested();
                if (node.Field("Class")?.Key != Key.HashLower("Restart") ||
                    node.Field("Type")?.Key != role || !node.Flag("CreatedAtStart"))
                {
                    continue;
                }
                if (network && (node.Flag("AbsentInNetGames") ||
                    node.Field("restart_types") is not { Kind: QbTokenType.StartArray } modes ||
                    !modes.Elements().Any(mode => mode.Kind == QbTokenType.Name && mode.Key == multiplayer)))
                {
                    continue;
                }
                var position = node.Require("Pos").Vector;
                var angles = node.Require("Angles").Vector;
                var eye = position + Vector3.UnitY * (float)MeshLevelPolicy.ThawWorldzoneWalkEyeHeight;
                if (facing is not null || angles.X != 0 || angles.Z != 0 || !float.IsFinite(angles.Y) ||
                    Vector3.Clamp(position, bounds.Minimum, bounds.Maximum) != position ||
                    Vector3.Clamp(eye, bounds.Minimum, bounds.Maximum) != eye)
                {
                    return null;
                }
                facing = CameraPose.LookAt(eye, eye + new Vector3(MathF.Sin(angles.Y), 0, MathF.Cos(angles.Y)), Vector3.UnitY);
            }
            return facing;
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return null;
        }
    }
}
