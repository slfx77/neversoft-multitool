// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The selected steady TOD level-colour channel, independent of ambient/directional lighting.</summary>
internal sealed record Ps2WorldzoneLevelTint(uint Colour, uint LightGroup, uint ResetLightGroup)
{
    internal Ps2WorldzoneFog? Fog { get; init; }

    private const string Zone = "worlds/worldzones/z_sm/z_sm.pak.ps2";
    private const string NetworkZone = "worlds/worldzones/z_sm/z_sm_net.pak.ps2";
    private const string ZoneScript = "worlds/worldzones/z_sm/z_sm_scripts.qb.ps2";
    private const string LevelsScript = "scripts/game/levels.qb.ps2";
    private const string ManagerScript = "scripts/engine/tod_manager.qb.ps2";
    private const string MainSystem = "tod_manager_system_main_params";
    // SLUS_212.95 0x172F78 resets the excluded group with this non-neutral sentinel so its
    // CGeomNode overrides the scene tint. Ordinary VU colour modulation does not write alpha.
    internal const uint ResetColour = 0x81808080;
    private static readonly uint ScriptType = Key.HashLower(".sqb");
    private static readonly uint ScriptKey = Key.HashLower(@"worlds\worldzones\z_sm\z_sm_scripts.qb");

    /// <summary>Reads one owned zone script and one same-install pair of game scripts, once per preparation.</summary>
    internal static Ps2WorldzoneLevelTint? TryRead(AssetSource worldzone, byte[] zoneBytes,
        WorldzoneTimeOfDay time, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(worldzone);
        ArgumentNullException.ThrowIfNull(zoneBytes);
        token.ThrowIfCancellationRequested();
        try
        {
            var network = worldzone.EntryName.Equals("z_sm_net.pak.ps2", StringComparison.OrdinalIgnoreCase);
            if (Preset(time) is null || Ps2WorldzoneInstall.FromZone(worldzone, token, network ? NetworkZone : Zone) is null ||
                (network && !SharesNetworkZoneParameters(worldzone, token)))
            {
                return null;
            }
            var matches = PakArchive.GetTypedEntries(zoneBytes).Where(pair => pair.TypeHash == ScriptType &&
                pair.Entry.PakAssetChecksum == ScriptKey).Select(static pair => pair.Entry).Take(2).ToArray();
            token.ThrowIfCancellationRequested();
            if (matches is not [var entry] || !entry.FullName.Equals(ZoneScript, StringComparison.OrdinalIgnoreCase) ||
                entry.InCompanion || entry.Offset < 0 || entry.Size <= 0 || entry.Offset > zoneBytes.LongLength - entry.Size)
            {
                return null;
            }
            var pair = Ps2WorldzoneGameScripts.TryReadPair(worldzone, zoneBytes, LevelsScript, ManagerScript, token);
            if (pair is not { } scripts)
            {
                return null;
            }
            using var input = new MemoryStream(zoneBytes, checked((int)entry.Offset), checked((int)entry.Size), false);
            return Read(QbFile.Parse(input, entry.FullName, token), scripts.First, scripts.Second, time, token);
        }
        catch (Exception error) when (error is (InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException
                                      or OverflowException or IndexOutOfRangeException or NotSupportedException) &&
                                      ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool SharesNetworkZoneParameters(AssetSource source, CancellationToken token)
    {
        // Zone_SetAppropriateMap chooses NetSkateZones for PS2 multiplayer; the outdoor
        // level palette belongs to the same Z_SM_Params used by the ordinary SkateZones entry.
        var file = Ps2WorldzoneGameScripts.TryRead(source, "scripts/game/zone_links.qb.ps2", token);
        if (file is null)
        {
            return false;
        }
        var links = new Thps3ProQb(file, token);
        var offline = links.RequireGlobal("SkateZones").Require("Z_SM");
        var network = links.RequireGlobal("NetSkateZones").Require("Z_SM_Net");
        var parameters = Key.HashLower("Z_SM_Params");
        return offline.Require("name").Text.Equals("Z_SM", StringComparison.OrdinalIgnoreCase) &&
               network.Require("name").Text.Equals("Z_SM_Net", StringComparison.OrdinalIgnoreCase) &&
               offline.Require("params_struct").Key == parameters && network.Require("params_struct").Key == parameters;
    }

    /// <summary>Follows the manifest's original main-system reference and selected preset without running scripts.</summary>
    internal static Ps2WorldzoneLevelTint? Read(QbFile zoneScript, QbFile levelsScript, QbFile managerScript,
        WorldzoneTimeOfDay time, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Preset(time) is not { } preset)
        {
            return null;
        }
        try
        {
            var levels = new Thps3ProQb(levelsScript, token);
            var manager = new Thps3ProQb(managerScript, token);
            var zone = new Thps3ProQb(zoneScript, token);
            var level = levels.RequireGlobal("Level_Z_SM");
            if (level.Require("structure_name").Key != Key.HashLower("Level_Z_SM") ||
                !level.Require("level").Text.Equals("Z_SM", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            var parameters = level.Require("tod_manager_params");
            if (!parameters.Require("active").Boolean)
            {
                return null;
            }
            Thps3ProQb.Value? main = null;
            foreach (var system in parameters.Require("systems").Elements())
            {
                token.ThrowIfCancellationRequested();
                if (!system.Fields().Any(field => field.Key.Key == Key.HashLower(MainSystem)))
                {
                    continue;
                }
                if (main is not null || !IsLiteralMainSystem(system))
                {
                    return null;
                }
                main = system;
            }
            if (main is not { } selected)
            {
                return null;
            }
            var systemParameters = manager.RequireGlobal(MainSystem);
            if (systemParameters.Require("global_effects_state_id").Key != Key.HashLower("tod_main_scene"))
            {
                return null;
            }
            var update = systemParameters.Require("level_light_update_params");
            var include = update.Require("light_group").Key;
            var reset = update.Require("reset_light_group").Key;
            // The audited retail sweep colours outdoor, resets indoor, and leaves other groups
            // (including nolevellights) alone. Other update policies need their own evidence.
            if (include != Key.HashLower("outdoor") || reset != Key.HashLower("indoor"))
            {
                return null;
            }
            var state = zone.Global(selected.Require(preset).Key) ?? throw zone.Bad("Missing selected TOD state.");
            var r = state.Require("lev_red").Integer;
            var g = state.Require("lev_green").Integer;
            var b = state.Require("lev_blue").Integer;
            if (r is < 0 or > 255 || g is < 0 or > 255 || b is < 0 or > 255)
            {
                return null;
            }
            token.ThrowIfCancellationRequested();
            // 0x1774C4-0x1774E0 packs lev_* with GS-neutral alpha, not ambient RGB.
            return new Ps2WorldzoneLevelTint(0x80000000u | (uint)b << 16 | (uint)g << 8 | (uint)r, include, reset)
            {
                Fog = Ps2WorldzoneFog.Read(state)
            };
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException
                                      or IndexOutOfRangeException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool IsLiteralMainSystem(Thps3ProQb.Value system)
    {
        var references = 0;
        var fields = new HashSet<uint>();
        foreach (var (key, data) in system.Fields())
        {
            if (!fields.Add(key.Key))
            {
                return false;
            }
            if (key.Key == Key.HashLower(MainSystem) && data is null)
            {
                references++;
            }
            else if (data?.Kind != QbTokenType.Name ||
                     (key.Key != Key.HashLower("morning") && key.Key != Key.HashLower("afternoon") &&
                      key.Key != Key.HashLower("evening") && key.Key != Key.HashLower("night")))
            {
                // Do not silently ignore an inline override or another inherited parameter block.
                return false;
            }
        }
        return references == 1;
    }

    // All is the existing inspection selection, using the same afternoon preset as the sky.
    private static string? Preset(WorldzoneTimeOfDay time) => time switch
    {
        WorldzoneTimeOfDay.Day or WorldzoneTimeOfDay.All => "afternoon",
        WorldzoneTimeOfDay.Night => "night",
        _ => null
    };
}
