// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

internal enum DhjWiiGhostCourseStatus { Missing, Resolved, Ambiguous }

internal sealed record DhjWiiGhostCourse(string DisplayName, string Zone, string Sky, uint LoadScriptChecksum,
    uint LevelChecksum, string PackagePath, ArchiveEntry Scene, ArchiveEntry Texture);

internal sealed record DhjWiiGhostCourseMatch(DhjWiiGhostCourseStatus Status, DhjWiiGhostCourse? Course = null,
    string? Reason = null);

/// <summary>Joins a saved event to its declared Wii headzone and its original paired GX members.</summary>
internal sealed class DhjWiiGhostCourseCatalog
{
    private static readonly string[] EventAreas = ["alp", "chi", "edn", "hk", "med", "mp", "rio", "sf"];
    private readonly List<Thps3ProQb> _events = [];
    private readonly string[] _text;
    private readonly Thps3ProQb? _levels;
    private readonly string? _unavailable;

    private DhjWiiGhostCourseCatalog(string? install, string? textPackage, string[] text, Thps3ProQb? levels,
        string? unavailable = null)
    {
        Install = install;
        TextPackage = textPackage;
        _text = text;
        _levels = levels;
        _unavailable = unavailable;
    }

    internal string? Install { get; }
    internal string? TextPackage { get; }

    internal static DhjWiiGhostCourseCatalog Read(string qbPackage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var package = Path.GetFullPath(qbPackage);
        var directory = Path.GetDirectoryName(package);
        if (!string.Equals(Path.GetFileName(package), "qb.pak.ngc", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(directory), "pak", StringComparison.OrdinalIgnoreCase)
            || Path.GetDirectoryName(directory) is not { } install)
        {
            return new(null, null, [], null, "The original Wii installation is unavailable.");
        }

        var textPackage = Path.Combine(directory!, "languages", "textdict.pak.ngc");
        if (!File.Exists(textPackage))
        {
            return new(install, null, [], null, "The original Wii text dictionary is unavailable.");
        }

        try
        {
            var text = DhjWiiGhostAssets.ReadDictionary(textPackage, token);
            using var input = File.OpenRead(package);
            var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token);
            var levels = DhjWiiGhostAppearance.ReadNamedScript(input, entries, "scripts/game/levels.qb.ngc", 256 * 1024, token);
            var catalog = new DhjWiiGhostCourseCatalog(install, textPackage, text, levels);
            foreach (var area in EventAreas)
            {
                var path = $"scripts/game/thdj_events/events_{area}.qb.ngc";
                catalog._events.Add(DhjWiiGhostAppearance.ReadNamedScript(input, entries, path, 64 * 1024, token));
            }
            return catalog;
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException or FileNotFoundException or DirectoryNotFoundException)
        {
            return new(install, textPackage, [], null, error.Message);
        }
    }

    internal DhjWiiGhostCourseMatch Resolve(uint eventChecksum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_levels is null || Install is null)
        {
            return new(DhjWiiGhostCourseStatus.Missing, Reason: _unavailable);
        }

        Thps3ProQb.Value? selected = null;
        foreach (var script in _events)
        {
            token.ThrowIfCancellationRequested();
            if (script.IsAmbiguousGlobal(eventChecksum))
            {
                return new(DhjWiiGhostCourseStatus.Ambiguous, Reason: "The original event has multiple declarations.");
            }
            if (script.Global(eventChecksum) is { } entry)
            {
                if (selected.HasValue)
                {
                    return new(DhjWiiGhostCourseStatus.Ambiguous, Reason: "Multiple event scripts declare the saved event.");
                }
                selected = entry;
            }
        }
        if (selected is not { } definition)
        {
            return new(DhjWiiGhostCourseStatus.Missing, Reason: "The saved event has no original course declaration.");
        }

        try
        {
            var load = ReadEventLevel(definition);
            var body = _levels.Function(load);
            // The retail loader consists of one literal load_level { Level_<zone> } call.
            if (body is null || body.Value.Span is not [var command, { Type: QbTokenType.StartStruct },
                    { Type: QbTokenType.Name } argument, { Type: QbTokenType.EndStruct }]
                || !Thps3ProQb.Named(command, "load_level"))
            {
                return new(DhjWiiGhostCourseStatus.Missing, Reason: "Unsupported Wii course loader.");
            }

            var id = argument.NameChecksum;
            var level = _levels.Global(id) ?? throw new InvalidDataException("Missing original Wii level definition.");
            var name = ReadText(level, "name");
            var zone = ReadText(level, "level");
            var sky = ReadText(level, "sky");
            if (!IsZone(zone) || level.Require("structure_name").Key != id || id != Key.HashLower("Level_" + zone)
                || load != Key.HashLower("Load_" + zone))
            {
                return new(DhjWiiGhostCourseStatus.Missing, Reason: "The original loader and zone identity disagree.");
            }

            var path = DhjWiiGhostAssets.ResolvePath(Install, $"worlds/worldZones/{zone}/{zone}.pak.ngc", token);
            using var input = File.OpenRead(path);
            var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token);
            var prefix = $"worlds\\worldzones\\{zone}\\{zone}";
            var scene = RequireMember(entries, ".geom", prefix + ".scn");
            var texture = RequireMember(entries, ".tex", prefix + ".tex");
            if (scene.PakParentChecksum != texture.PakAssetChecksum)
            {
                return new(DhjWiiGhostCourseStatus.Missing, Reason: "The original zone scene does not reference its texture bank.");
            }
            return new(DhjWiiGhostCourseStatus.Resolved, new(name, zone, sky, load, id, path, scene, texture));
        }
        catch (Exception error) when (error is InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
        {
            return new(DhjWiiGhostCourseStatus.Missing, Reason: error.Message);
        }
    }

    private static uint ReadEventLevel(Thps3ProQb.Value definition)
    {
        if (definition.Field("level") is { } direct)
        {
            return direct.Key;
        }
        // Two original Rio events inherit their level from one unnamed same-script structure.
        var parents = definition.Fields().Where(static field => field.Data is null).Take(2).ToArray();
        if (parents is [{ Key: var parent }] && definition.Source.Global(parent.Key) is { } source)
        {
            return source.Require("level").Key;
        }
        throw new InvalidDataException("The Wii event has no unique literal or inherited level.");
    }

    private string ReadText(Thps3ProQb.Value definition, string field)
    {
        var index = definition.Require(field).Key;
        return index < _text.Length && !string.IsNullOrWhiteSpace(_text[index])
            ? _text[index] : throw new InvalidDataException($"Invalid Wii course dictionary index for '{field}'.");
    }

    private static bool IsZone(string name) => name.StartsWith("Z_", StringComparison.OrdinalIgnoreCase)
        && name.Length > 2 && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static ArchiveEntry RequireMember(List<ArchiveEntry> entries, string type, string name)
    {
        var key = Key.HashLower(name);
        var matches = entries.Where(entry => entry.PakAssetChecksum == key).Take(2).ToArray();
        if (matches is [var match] && match.PakTypeHash == Key.HashLower(type) && !match.InCompanion)
        {
            return match;
        }
        throw new InvalidDataException($"Missing or ambiguous Wii course member '{name}'.");
    }
}
