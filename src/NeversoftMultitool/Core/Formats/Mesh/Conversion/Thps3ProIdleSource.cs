using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves the gameplay Idle registration from the profile's original THPS3 PS2 loader scripts.</summary>
internal static class Thps3ProIdleSource
{
    internal static IReadOnlyList<(string Name, SkaAnimation Animation)> Resolve(
        MeshImportRequest request, Thps3ProProfile profile, int boneCount)
    {
        if (request.SkaAnimations is { Count: > 0 } supplied) return supplied.ToArray();
        if (!profile.Body.AnimationScript.Equals("skater_m", StringComparison.OrdinalIgnoreCase)) return [];
        var loader = ReadCompanion(request, "skater_m.qb");
        if (loader is null || !Statements(loader, "animload_skater_m").Any(line =>
                line.Count == 1 && Named(loader.Tokens[line.Start], "animload_skater_m_basics"))) return [];
        var basics = ReadCompanion(request, "skater_m_basics.qb");
        if (basics is null) return [];
        string? path = null;
        foreach (var (start, count) in Statements(basics, "animload_skater_m_basics"))
        {
            var tokens = basics.Tokens;
            if (count != 7 || !Named(tokens[start], "LoadAnim") || !Named(tokens[start + 1], "name") ||
                tokens[start + 2].Type != QbTokenType.Equals || tokens[start + 3].Type != QbTokenType.String ||
                !Named(tokens[start + 4], "descChecksum") || tokens[start + 5].Type != QbTokenType.Equals ||
                !Named(tokens[start + 6], "Idle")) continue;
            if (path is not null) throw new InvalidDataException("The gameplay loader has multiple Idle registrations.");
            path = tokens[start + 3].StringValue?.Replace('\\', '/');
        }
        if (path is null) return [];
        if (!path.StartsWith("anims/skater_m/", StringComparison.OrdinalIgnoreCase) ||
            path.Count(character => character == '/') != 2 || !path.EndsWith(".ska", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(path).Length == 0)
        {
            throw new InvalidDataException($"Unsupported THPS3 skater animation path '{path}'.");
        }
        var token = request.CancellationToken;
        using var install = Thps3ProOutfitInstall.Open(request.Source);
        var bytes = install.ReadPackage("anims.pre", path, token) ?? install.ReadLoose(path, token);
        if (bytes is null) return [];
        request.Thps3SourceRead?.Invoke(path, bytes);
        token.ThrowIfCancellationRequested();
        var clip = SkaFile.Parse(bytes);
        if (!clip.HasCompleteThps3Payload || clip.BoneTracks.Length != boneCount ||
            clip.BoneTracks.Where((track, slot) => track.BoneIndex != slot).Any())
        {
            throw new InvalidDataException($"Gameplay Idle '{path}' does not match the selected {boneCount}-bone THPS3 skin.");
        }
        return [(Path.GetFileNameWithoutExtension(path), clip)];
    }

    private static QbFile? ReadCompanion(MeshImportRequest request, string name)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        var bytes = request.Source.TryReadRelativeCompanion(name);
        if (bytes is null) return null;
        request.Thps3SourceRead?.Invoke("scripts/" + name, bytes);
        return ScriptAssetParser.ParseQb(new BufferedAssetSource(name, name, bytes), request.CancellationToken);
    }

    // Restrict this static lookup to unconditional whole statements of the named function.
    private static IEnumerable<(int Start, int Count)> Statements(QbFile file, string name)
    {
        var key = QbChecksum.HashLower(name);
        var matching = file.Items.Where(item => item.Kind == QbItemKind.Script && item.NameChecksum == key).Take(2).ToArray();
        if (matching.Length > 1) throw new InvalidDataException($"Duplicate animation loader '{name}'.");
        if (matching.Length == 0) yield break;
        var item = matching[0];
        var start = item.StartTokenIndex + 2;
        var depth = 0;
        for (var index = start; index < item.EndTokenIndex; index++)
        {
            var kind = file.Tokens[index].Type;
            if (kind is not (QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber or QbTokenType.KeywordEndScript))
                continue;
            if (index > start)
            {
                var command = file.Tokens[start].Type;
                if (command is QbTokenType.KeywordIf or QbTokenType.KeywordSwitch or QbTokenType.KeywordBegin)
                    depth++;
                else if (command is QbTokenType.KeywordEndIf or QbTokenType.KeywordEndSwitch or QbTokenType.KeywordRepeat)
                    depth--;
                else if (depth == 0) yield return (start, index - start);
            }
            start = index + 1;
        }
    }

    private static bool Named(QbToken token, string name) =>
        token.Type == QbTokenType.Name && token.NameChecksum == QbChecksum.HashLower(name);
}
