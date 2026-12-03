// SPDX-License-Identifier: 0BSD
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Literal DFF lighting installed by Foundry's load script before its world geometry is loaded.</summary>
internal sealed record Thps3Ps2ParkLighting(Thps3Ps2ParkLighting.Rgb Ambient, float AmbientModulation,
    IReadOnlyList<Thps3Ps2ParkLighting.DirectionalLight> Directions)
{
    internal readonly record struct Rgb(byte R, byte G, byte B);
    internal readonly record struct DirectionalLight(Rgb Color, float Pitch, float Heading, bool Active, float Modulation);

    private const string Setup = "SetUpFoundryLights";
    private static readonly HashSet<uint> OtherLoadCommands = new[]
    {
        "AddMusicTrack", "DisplayProperLoadingScreen", "CareerStartLevel", "LoadLevelGeometry", "LoadNodeArray",
        "LoadTerrain", "SetRenderModeVU", "SetBackgroundColor", "SetBSPAmbientColor", "SetClippingDistances",
        "Foun_Startup", "UnloadPreFile"
    }.Select(Key.HashLower).ToHashSet();

    internal static Thps3Ps2ParkLighting? Read(QbFile levels, string loadScriptName, QbFile lights, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(levels);
        ArgumentNullException.ThrowIfNull(lights);
        token.ThrowIfCancellationRequested();
        if (!string.Equals(loadScriptName, "Load_Foun", StringComparison.OrdinalIgnoreCase) ||
            !CallsSetup(FindBody(levels, loadScriptName, token), token))
        {
            return null;
        }

        var statements = new Statements(FindBody(lights, Setup, token));
        var directions = new DirectionalLight[3];
        for (var i = 0; i < directions.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var color = statements.Next();
            var rotation = statements.Next();
            var active = statements.Next();
            if (!Command(color, "SetDFFDirectColor", 16) || !Index(color, "lightIndex", i) || !ReadRgb(color[4..], out var rgb) ||
                !Command(rotation, "SetDFFDirectRotation", 10) || !Index(rotation, "lightIndex", i) ||
                !Number(rotation[4..], "pitch", out var pitch) || !Number(rotation[7..], "heading", out var heading) ||
                !Command(active, "SetDFFDirectActive", 7) || !Index(active, "lightIndex", i) ||
                !Integer(active[4..], "activated", out var enabled) || enabled is not (0 or 1))
            {
                return null;
            }
            directions[i] = new DirectionalLight(rgb, pitch, heading, enabled == 1, 0);
        }

        var ambient = statements.Next();
        var factor = statements.Next();
        if (!Command(ambient, "SetDFFAmbientColor", 15) || ambient[1].Type != QbTokenType.StartStruct ||
            ambient[^1].Type != QbTokenType.EndStruct || !ReadRgb(ambient[2..^1], out var ambientColor) ||
            !Command(factor, "SetDynamicLightModulationFactor", 5) || !Thps3ProQb.Named(factor[1], "ambient") ||
            !Number(factor[2..], "value", out var ambientModulation))
        {
            return null;
        }

        for (var i = 0; i < directions.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var line = statements.Next();
            if (!Command(line, "SetDynamicLightModulationFactor", 7) || !Index(line, "directional", i) ||
                !Number(line[4..], "value", out var modulation))
            {
                return null;
            }
            directions[i] = directions[i] with { Modulation = modulation };
        }
        return statements.Next().IsEmpty ? new(ambientColor, ambientModulation, Array.AsReadOnly(directions)) : null;
    }

    // Statement boundaries matter here: the same name used as an argument, or inside a conditional,
    // cannot establish an unconditional call. Other admitted lines are Foundry's ordinary load commands.
    private static bool CallsSetup(ReadOnlySpan<QbToken> body, CancellationToken token)
    {
        var lines = new Statements(body);
        var found = false;
        while (lines.Next() is { IsEmpty: false } line)
        {
            token.ThrowIfCancellationRequested();
            if (Thps3ProQb.Named(line[0], Setup))
            {
                if (found || line.Length != 1)
                {
                    return false;
                }
                found = true;
                continue;
            }
            if (!IsOrdinaryLoadStatement(line) || (!found && Thps3ProQb.Named(line[0], "LoadLevelGeometry")))
            {
                return false;
            }
        }
        return found;
    }

    private static bool IsOrdinaryLoadStatement(ReadOnlySpan<QbToken> line)
    {
        if (line[0].Type != QbTokenType.Name || !OtherLoadCommands.Contains(line[0].NameChecksum))
        {
            return false;
        }

        var depth = 0;
        foreach (var argument in line[1..])
        {
            switch (argument.Type)
            {
                case QbTokenType.StartStruct:
                    depth++;
                    break;
                case QbTokenType.EndStruct:
                    if (--depth < 0)
                    {
                        return false;
                    }
                    break;
                case QbTokenType.Name when !Thps3ProQb.Named(argument, Setup):
                case QbTokenType.Equals or QbTokenType.String or QbTokenType.Integer or QbTokenType.Float:
                    break;
                default:
                    return false;
            }
        }
        return depth == 0;
    }

    // Preserve both QB line-ending types and exclude functions defined inside literal data.
    private static ReadOnlySpan<QbToken> FindBody(QbFile file, string name, CancellationToken token)
    {
        var tokens = CollectionsMarshal.AsSpan(file.Tokens);
        if (tokens.IsEmpty || tokens[^1].Type != QbTokenType.EndOfFile)
        {
            return [];
        }
        var depth = 0;
        var body = ReadOnlySpan<QbToken>.Empty;
        var found = false;
        for (var i = 0; i < tokens.Length - 1; i++)
        {
            token.ThrowIfCancellationRequested();
            switch (tokens[i].Type)
            {
                case QbTokenType.StartStruct or QbTokenType.StartArray:
                    depth++;
                    break;
                case QbTokenType.EndStruct or QbTokenType.EndArray:
                    if (--depth < 0)
                    {
                        return [];
                    }
                    break;
                case QbTokenType.EndOfFile or QbTokenType.KeywordEndScript:
                    return [];
                case QbTokenType.KeywordScript:
                    if (++i >= tokens.Length || tokens[i].Type != QbTokenType.Name)
                    {
                        return [];
                    }
                    var matches = depth == 0 && Thps3ProQb.Named(tokens[i], name);
                    var start = ++i;
                    i = FindScriptEnd(tokens, start, token);
                    if (i < 0 || (matches && found))
                    {
                        return [];
                    }
                    if (matches)
                    {
                        body = tokens[start..i];
                        found = true;
                    }
                    break;
                case QbTokenType.Name when depth == 0 && Thps3ProQb.Named(tokens[i], name) &&
                                           tokens[i + 1].Type == QbTokenType.Equals:
                    return [];
            }
        }
        return depth == 0 ? body : [];
    }

    private static int FindScriptEnd(ReadOnlySpan<QbToken> tokens, int start, CancellationToken token)
    {
        for (var index = start; index < tokens.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            switch (tokens[index].Type)
            {
                case QbTokenType.KeywordEndScript:
                    return index;
                case QbTokenType.KeywordScript or QbTokenType.EndOfFile:
                    return -1;
            }
        }
        return -1;
    }

    private static bool ReadRgb(ReadOnlySpan<QbToken> fields, out Rgb color)
    {
        color = default;
        if (!Integer(fields, "r", out var r) || !Integer(fields[3..], "g", out var g) ||
            !Integer(fields[6..], "b", out var b) || !Integer(fields[9..], "alpha", out var alpha) ||
            r is < 0 or > 255 || g is < 0 or > 255 || b is < 0 or > 255 || alpha != 0)
        {
            return false;
        }
        color = new Rgb((byte)r, (byte)g, (byte)b);
        return true;
    }

    private static bool Command(ReadOnlySpan<QbToken> line, string name, int length) =>
        line.Length == length && Thps3ProQb.Named(line[0], name);

    private static bool Index(ReadOnlySpan<QbToken> line, string name, int expected) =>
        Integer(line[1..], name, out var index) && index == expected;

    private static bool Integer(ReadOnlySpan<QbToken> fields, string name, out int value)
    {
        value = fields[2].IntValue;
        return Thps3ProQb.Assigns(fields, 0, name, QbTokenType.Integer);
    }

    private static bool Number(ReadOnlySpan<QbToken> fields, string name, out float value)
    {
        value = fields[2].FloatValue;
        return Thps3ProQb.Assigns(fields, 0, name, QbTokenType.Float) && float.IsFinite(value);
    }

    private ref struct Statements(ReadOnlySpan<QbToken> body)
    {
        private ReadOnlySpan<QbToken> _remaining = body;

        internal ReadOnlySpan<QbToken> Next()
        {
            while (!_remaining.IsEmpty && EndOfLine(_remaining[0]))
            {
                _remaining = _remaining[1..];
            }
            var end = 0;
            while (end < _remaining.Length && !EndOfLine(_remaining[end]))
            {
                end++;
            }
            var line = _remaining[..end];
            _remaining = _remaining[end..];
            return line;
        }

        private static bool EndOfLine(QbToken token) => token.Type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber;
    }
}
