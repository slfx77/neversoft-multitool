// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Collections.ObjectModel;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.IO;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Joins the original Wii event menu's images to their named course loaders.</summary>
internal static class DhjWiiCourseArtworkCatalog
{
    private const int MaximumScriptBytes = 64 * 1024;
    private static readonly uint ScriptType = Key.HashLower(".qb");
    private static readonly string[] EventAreas = ["alp", "chi", "edn", "hk", "med", "mp", "rio", "sf"];

    internal static IReadOnlyDictionary<uint, uint> Read(Stream qb, IReadOnlyList<ArchiveEntry> entries,
        IReadOnlyList<DhjWiiGhostCourse> courses, IReadOnlySet<uint> availableImages, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(qb);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(courses);
        ArgumentNullException.ThrowIfNull(availableImages);
        token.ThrowIfCancellationRequested();

        var loaders = courses.Select(static course => course.LoadScriptChecksum).ToHashSet();
        var images = new Dictionary<uint, uint>();
        var sources = EventAreas.Select(area => FindScript(entries, $"scripts/game/thdj_events/events_{area}.qb.ngc",
                token)).OfType<ArchiveEntry>().OrderBy(static entry => entry.Offset);
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            var bytes = DhjWiiGhostAppearance.ReadMember(qb, source, MaximumScriptBytes);
            if (!QbSectionParser.IsSectionedQb(bytes) || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4)) != bytes.Length)
            {
                throw new InvalidDataException($"The Wii event script '{source.FullName}' is not a complete sectioned QB.");
            }

            var tokens = QbSectionParser.ParseLiteralGlobals(new BorrowedBinaryReader(bytes, token), source.FullName);
            var script = new Thps3ProQb(new QbFile { FileName = source.FullName, Tokens = tokens }, token);
            foreach (var id in GlobalKeys(tokens, token))
            {
                if (script.IsAmbiguousGlobal(id) || script.Global(id) is not { Kind: QbTokenType.StartStruct } row ||
                    ReadLoader(row) is not { } loader || !loaders.Contains(loader) ||
                    row.Field("image") is not { Kind: QbTokenType.Name } image ||
                    image.Key == 0 || !availableImages.Contains(image.Key))
                {
                    continue;
                }

                // The frontend cycles through event images. A single course tile
                // uses the first available authored event image in archive and section order.
                images.TryAdd(loader, image.Key);
            }
        }

        return new ReadOnlyDictionary<uint, uint>(images);
    }

    private static ArchiveEntry? FindScript(IReadOnlyList<ArchiveEntry> entries, string path, CancellationToken token)
    {
        var checksum = Key.HashLower(path.Replace('/', '\\'));
        ArchiveEntry? found = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var samePath = entry.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase);
            if (!samePath && entry.PakAssetChecksum != checksum)
            {
                continue;
            }

            if (found is not null || !samePath || entry.PakAssetChecksum != checksum || entry.PakTypeHash != ScriptType
                || entry.InCompanion || entry.IsCompressed)
            {
                throw new InvalidDataException($"The Wii event script '{path}' is ambiguous or invalid.");
            }

            found = entry;
        }

        return found;
    }

    private static uint? ReadLoader(Thps3ProQb.Value row)
    {
        if (row.Field("level") is { } direct)
        {
            return direct.Kind == QbTokenType.Name ? direct.Key : null;
        }

        // The original Rio events can borrow a loader from one unnamed same-script structure.
        var parents = row.Fields().Where(static field => field.Data is null).Take(2).ToArray();
        return parents is [{ Key: var parent }] && !row.Source.IsAmbiguousGlobal(parent.Key) &&
               row.Source.Global(parent.Key) is { Kind: QbTokenType.StartStruct } inherited &&
               inherited.Field("level") is { Kind: QbTokenType.Name } level
            ? level.Key : null;
    }

    private static IEnumerable<uint> GlobalKeys(IReadOnlyList<QbToken> tokens, CancellationToken token)
    {
        var depth = 0;
        for (var i = 0; i < tokens.Count - 1; i++)
        {
            token.ThrowIfCancellationRequested();
            var current = tokens[i];
            if (depth == 0 && current.Type == QbTokenType.Name && tokens[i + 1].Type == QbTokenType.Equals)
            {
                yield return current.NameChecksum;
            }

            if (current.Type is QbTokenType.StartStruct or QbTokenType.StartArray)
            {
                depth++;
            }
            else if (current.Type is QbTokenType.EndStruct or QbTokenType.EndArray)
            {
                depth--;
            }
        }
    }
}
