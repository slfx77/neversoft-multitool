// SPDX-License-Identifier: 0BSD
using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.CLI;

/// <summary>Reports a saved event's starting scene and authored course connectivity.</summary>
internal sealed class QbGhostCourseReport(
    string? install, string? textPackage, DhjWiiGhostCourseMatch match, IReadOnlyList<DhjWiiZoneLink>? graph, string? graphReason)
{
    internal string? TextPackage => textPackage;
    internal string? ZonePackage => match.Course?.PackagePath;

    internal static QbGhostCourseReport Read(string scriptPackage, uint eventChecksum, CancellationToken token)
    {
        var catalog = DhjWiiGhostCourseCatalog.Read(scriptPackage, token);
        var match = catalog.Resolve(eventChecksum, token);
        if (match.Course is not { } course)
        {
            return new(catalog.Install, catalog.TextPackage, match, null, null);
        }
        try
        {
            var links = DhjWiiZoneLinks.Read(scriptPackage, token);
            return new(catalog.Install, catalog.TextPackage, match, links.Reachable(course, token), null);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return new(catalog.Install, catalog.TextPackage, match, null, error.Message);
        }
    }

    internal void Write(Utf8JsonWriter writer, CancellationToken token)
    {
        writer.WriteStartObject("course");
        writer.WriteString("status", match.Status switch
        {
            DhjWiiGhostCourseStatus.Resolved => "resolved",
            DhjWiiGhostCourseStatus.Ambiguous => "ambiguous",
            _ => "missing"
        });
        if (match.Reason is { } reason)
        {
            writer.WriteString("reason", reason);
        }
        if (install is not null && match.Course is { } course)
        {
            writer.WriteString("name", course.DisplayName);
            writer.WriteString("zone", course.Zone);
            writer.WriteString("sky", course.Sky);
            writer.WriteString("loadScriptChecksum", Hex(course.LoadScriptChecksum));
            writer.WriteString("levelChecksum", Hex(course.LevelChecksum));
            writer.WriteString("package", Path.GetRelativePath(install, course.PackagePath).Replace('\\', '/'));
            WriteMember(writer, "scene", course.Scene);
            WriteMember(writer, "texture", course.Texture);
        }
        if (graph is not null)
        {
            writer.WriteStartArray("reachableZones");
            foreach (var node in graph)
            {
                token.ThrowIfCancellationRequested();
                writer.WriteStartObject();
                writer.WriteString("nodeChecksum", Hex(node.NodeChecksum));
                writer.WriteString("zone", node.Zone);
                writer.WriteStartArray("links");
                foreach (var link in node.Links)
                {
                    writer.WriteStringValue(Hex(link));
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        else if (graphReason is not null)
        {
            writer.WriteString("unavailableZoneGraph", graphReason);
        }
        writer.WriteEndObject();
    }

    private static void WriteMember(Utf8JsonWriter writer, string property, ArchiveEntry entry)
    {
        writer.WriteStartObject(property);
        writer.WriteString("checksum", Hex(entry.PakAssetChecksum));
        writer.WriteNumber("offset", entry.Offset);
        writer.WriteNumber("size", entry.Size);
        writer.WriteEndObject();
    }

    private static string Hex(uint value) => value.ToString("X8", CultureInfo.InvariantCulture);
}
