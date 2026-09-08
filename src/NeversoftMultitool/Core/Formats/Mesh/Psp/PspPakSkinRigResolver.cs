using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     Project 8 PSP authored skin ownership. A cutscene's local object manifest,
///     or the school banner's same-build global profile, joins literal model paths
///     and SkeletonName aliases to the selected PAK's raw +0x0C asset IDs.
///     Filenames, member order, compatible bone counts and payload hashes are not
///     ownership evidence. Extracted, nested and cross-build manifests are excluded.
/// </summary>
internal static class PspPakSkinRigResolver
{
    private const uint SkinType = 0x64112E85;
    private const uint SkeletonType = 0x7330095C;
    private const uint ScriptType = 0x5D796624;
    private const uint QbType = 0xA7F505C4;
    private static readonly uint ObjectsKey = Key("Objects");
    private static readonly uint TypeKey = Key("Type");
    private static readonly uint ExternalModelKey = Key("ExternalModelFile");
    private static readonly uint SkeletonKey = Key("SkeletonName");
    private static readonly uint ModelKey = Key("model");
    private static readonly uint BannerProfileKey = Key("profile_GO_SchoolBanner");

    internal static bool TryRead(ArchiveAssetBackend backend, out Map? map)
    {
        ArgumentNullException.ThrowIfNull(backend);
        map = null;
        try
        {
            if (backend.Type != ArchiveAssetType.Pak || backend.FileSystem.NestingDepth != 0
                                                     || !backend.ArchivePath.EndsWith(".pak.psp",
                                                         StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var path = Path.GetFullPath(backend.ArchivePath);
            var skins = backend.Entries.Where(entry => entry.PakTypeHash == SkinType).ToArray();
            var rigs = backend.Entries.Where(entry => entry.PakTypeHash == SkeletonType).ToArray();
            if (skins.Length == 0 || rigs.Length == 0)
            {
                return false;
            }

            List<Declaration> declarations;
            if (TryGetCutsceneManifestPath(path, out var manifestPath))
            {
                if (!TryReadQb(backend, manifestPath!, ScriptType, out var qb)
                    || !TryReadDeclarations(qb!, false, out declarations))
                {
                    return false;
                }
            }
            else if (TryGetSchoolDatapRoot(path, out var datapRoot))
            {
                // This profile is loaded globally, not from z_inschool_scripts.
                // Only the exact raw package under this build's datap is eligible.
                var globalPath = FindUniqueFile(datapRoot!, ["pak"], "qb.pak.psp");
                if (globalPath == null)
                {
                    return false;
                }

                var global = ArchiveAssetBackend.TryOpen(globalPath);
                if (global == null)
                {
                    return false;
                }

                try
                {
                    if (global.Type != ArchiveAssetType.Pak
                        || !TryReadQb(global, "scripts/profile_levelobj.qb.psp", QbType, out var qb)
                        || !TryReadDeclarations(qb!, true, out declarations))
                    {
                        return false;
                    }
                }
                finally
                {
                    global.FileSystem.Dispose();
                }
            }
            else
            {
                return false;
            }

            var bindings = new List<Binding>();
            foreach (var group in declarations.GroupBy(declaration => declaration.SkinKey))
            {
                // Duplicate declarations (even identical ones) and duplicate PAK
                // IDs are ambiguous. Never let first/last-wins select a rig.
                var authored = group.ToArray();
                if (authored.Length != 1 || authored[0].SkeletonKey == 0)
                {
                    continue;
                }

                var skin = skins.Where(entry => entry.PakAssetChecksum == group.Key).Take(2).ToArray();
                var rig = rigs.Where(entry => entry.PakAssetChecksum == authored[0].SkeletonKey)
                    .Take(2).ToArray();
                if (skin.Length != 1 || rig.Length != 1)
                {
                    continue;
                }

                bindings.Add(new Binding(group.Key, skin[0].Name, skin[0].Offset, skin[0].Size,
                    authored[0].SkeletonKey, rig[0].Name, rig[0].Offset, rig[0].Size));
            }

            bindings.Sort((left, right) => left.SkinOffset.CompareTo(right.SkinOffset));
            map = new Map(backend, path, bindings.AsReadOnly(), skins.Length);
            return true;
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            return false;
        }
    }

    internal static bool TryPrepare(
        ArchiveAssetBackend backend, ArchiveEntry skinEntry, PspGeMeshFile mesh,
        Map map, out PreparedBinding? prepared)
    {
        prepared = null;
        try
        {
            if (!ReferenceEquals(map.SourceBackend, backend)
                || backend.Type != ArchiveAssetType.Pak || backend.FileSystem.NestingDepth != 0
                || !string.Equals(map.ContainerPath, Path.GetFullPath(backend.ArchivePath),
                    StringComparison.OrdinalIgnoreCase)
                || skinEntry.PakTypeHash != SkinType
                || !backend.Entries.Any(entry => ReferenceEquals(entry, skinEntry)))
            {
                return false;
            }

            var matches = map.Bindings.Where(binding =>
                Matches(skinEntry, binding.SkinNameChecksum, binding.SkinEntryName,
                    binding.SkinOffset, binding.SkinSize)).Take(2).ToArray();
            if (matches.Length != 1)
            {
                return false;
            }

            var ownership = matches[0];
            var rigs = backend.Entries.Where(entry => entry.PakTypeHash == SkeletonType
                                                      && Matches(entry, ownership.SkeletonNameChecksum,
                                                          ownership.SkeletonEntryName,
                                                          ownership.SkeletonOffset, ownership.SkeletonSize)).Take(2)
                .ToArray();
            if (rigs.Length != 1)
            {
                return false;
            }

            var bytes = backend.ReadEntryBytes(rigs[0]);
            if (bytes.LongLength != ownership.SkeletonSize
                || !ThawSkeletonFile.IsExactLittleEndianThawSkeleton(bytes))
            {
                return false;
            }

            var skeleton = ThawSkeletonFile.Parse(bytes);
            if (!PspCutSkinRigResolver.HasCompleteCompatibleJointRange(mesh, skeleton.Bones.Length)
                || !XbxGeometryWriter.CanEmitExplicitSkin(mesh.Scene, skeleton, 1f))
            {
                return false;
            }

            prepared = new PreparedBinding(ownership, skeleton);
            return true;
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            return false;
        }
    }

    private static bool Matches(ArchiveEntry entry, uint key, string name, long offset, long size)
    {
        return entry.PakAssetChecksum == key && entry.Offset == offset && entry.Size == size
               && string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadQb(
        ArchiveAssetBackend backend, string relativePath, uint expectedType, out QbFile? qb)
    {
        qb = null;
        var entries = backend.Entries.Where(entry =>
                entry.FullName.Replace('\\', '/').Equals(relativePath, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (entries.Length != 1 || entries[0].PakTypeHash != expectedType)
        {
            return false;
        }

        var bytes = backend.ReadEntryBytes(entries[0]);
        if (bytes.LongLength != entries[0].Size || bytes.Length < 28
                                                || !QbSectionParser.IsSectionedQb(bytes)
                                                || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) !=
                                                bytes.Length)
        {
            return false;
        }

        qb = QbFile.Parse(bytes, entries[0].FullName);
        return qb.Tokens.Count > 0 && qb.Tokens[^1].Type == QbTokenType.EndOfFile
                                   && qb.Tokens[^1].Offset == bytes.Length;
    }

    // Token-based rather than decompiled-text matching: only literal, direct
    // fields establish ownership. Names resolved by a dictionary are never paths.
    internal static bool TryReadDeclarations(
        QbFile qb, bool bannerProfile, out List<Declaration> declarations)
    {
        declarations = [];
        var globals = qb.Items.Where(item => item.Kind == QbItemKind.Global
                                             && (!bannerProfile || item.NameChecksum == BannerProfileKey)).ToArray();
        if (bannerProfile && globals.Length != 1)
        {
            return false;
        }

        var manifestCount = 0;
        foreach (var item in globals)
        {
            var index = item.StartTokenIndex;
            if (index < 0 || index + 2 >= qb.Tokens.Count
                          || qb.Tokens[index].Type != QbTokenType.Name
                          || qb.Tokens[index + 1].Type != QbTokenType.Equals)
            {
                return false;
            }

            if (qb.Tokens[index + 2].Type != QbTokenType.StartStruct)
            {
                if (bannerProfile)
                {
                    return false;
                }

                continue;
            }

            if (!TryReadFields(qb.Tokens, index + 2, out var fields))
            {
                return false;
            }

            if (bannerProfile)
            {
                if (!TryReadEdge(qb.Tokens, fields, ModelKey, true, out var edge))
                {
                    return false;
                }

                declarations.Add(edge);
            }
            else if (fields.TryGetValue(ObjectsKey, out var objects))
            {
                manifestCount++;
                if (qb.Tokens[objects.Start].Type != QbTokenType.StartArray)
                {
                    return false;
                }

                for (var current = objects.Start + 1; current < objects.End;)
                {
                    if (IsSeparator(qb.Tokens[current].Type))
                    {
                        current++;
                        continue;
                    }

                    if (!TryReadFields(qb.Tokens, current, out var objectFields)
                        || !TryValueEnd(qb.Tokens, current, out var end))
                    {
                        return false;
                    }

                    current = end + 1;
                    var supportedType = objectFields.TryGetValue(TypeKey, out var type)
                                        && type.Start == type.End && qb.Tokens[type.Start].Type == QbTokenType.Name
                                        && (qb.Tokens[type.Start].NameChecksum == Key("InternalSkinnedModel")
                                            || qb.Tokens[type.Start].NameChecksum == Key("InternalSkinnedHead"));
                    if (!supportedType)
                    {
                        // A conflicting unsupported object must not disappear
                        // before the duplicate-model ownership check.
                        if (objectFields.ContainsKey(ExternalModelKey))
                        {
                            if (!TryReadModelKey(qb.Tokens, objectFields, ExternalModelKey,
                                    false, out var modelKey))
                            {
                                return false;
                            }

                            declarations.Add(new Declaration(modelKey, 0));
                        }

                        continue;
                    }

                    if (!TryReadEdge(qb.Tokens, objectFields, ExternalModelKey,
                            false, out var edge))
                    {
                        return false;
                    }

                    declarations.Add(edge);
                }
            }
        }

        return bannerProfile || manifestCount == 1;
    }

    private static bool TryReadEdge(
        IReadOnlyList<QbToken> tokens, Dictionary<uint, ValueRange> fields, uint modelField,
        bool relativeModel, out Declaration edge)
    {
        edge = default;
        if (!TryReadModelKey(tokens, fields, modelField, relativeModel, out var skinKey)
            || !fields.TryGetValue(SkeletonKey, out var rig) || rig.Start != rig.End
            || tokens[rig.Start].Type != QbTokenType.Name || tokens[rig.Start].NameChecksum == 0)
        {
            return false;
        }

        edge = new Declaration(skinKey, tokens[rig.Start].NameChecksum);
        return true;
    }

    private static bool TryReadModelKey(
        IReadOnlyList<QbToken> tokens, Dictionary<uint, ValueRange> fields, uint modelField,
        bool relativeModel, out uint skinKey)
    {
        skinKey = 0;
        if (!fields.TryGetValue(modelField, out var model) || model.Start != model.End
                                                           || tokens[model.Start].Type != QbTokenType.String)
        {
            return false;
        }

        var path = tokens[model.Start].StringValue?.Replace('/', '\\');
        if (string.IsNullOrEmpty(path) || path.Length > 512
                                       || path.Split('\\').Any(segment => segment.Length == 0 || segment is "." or "..")
                                       || path.Any(character =>
                                           char.IsControl(character) || character is ':' or '*' or '?' or '"')
                                       || !path.EndsWith(".skin", StringComparison.OrdinalIgnoreCase)
                                       || path.StartsWith("models\\", StringComparison.OrdinalIgnoreCase) ==
                                       relativeModel)
        {
            return false;
        }

        skinKey = Key(relativeModel ? "models\\" + path : path);
        return skinKey != 0;
    }

    private static bool TryReadFields(
        IReadOnlyList<QbToken> tokens, int start, out Dictionary<uint, ValueRange> fields)
    {
        fields = [];
        if (start < 0 || start >= tokens.Count || tokens[start].Type != QbTokenType.StartStruct
            || !TryValueEnd(tokens, start, out var end))
        {
            return false;
        }

        for (var index = start + 1; index < end;)
        {
            if (IsSeparator(tokens[index].Type))
            {
                index++;
                continue;
            }

            if (index + 2 >= end || tokens[index].Type != QbTokenType.Name
                                 || tokens[index + 1].Type != QbTokenType.Equals
                                 || !TryValueEnd(tokens, index + 2, out var valueEnd) || valueEnd >= end
                                 || !fields.TryAdd(tokens[index].NameChecksum, new ValueRange(index + 2, valueEnd)))
            {
                return false;
            }

            index = valueEnd + 1;
        }

        return true;
    }

    private static bool TryValueEnd(IReadOnlyList<QbToken> tokens, int start, out int end)
    {
        end = start;
        if (start < 0 || start >= tokens.Count)
        {
            return false;
        }

        var type = tokens[start].Type;
        if (type is QbTokenType.Name or QbTokenType.Integer or QbTokenType.HexInteger
            or QbTokenType.Enum or QbTokenType.Float or QbTokenType.String
            or QbTokenType.LocalString or QbTokenType.Vector or QbTokenType.Pair)
        {
            return true;
        }

        if (type is not (QbTokenType.StartStruct or QbTokenType.StartArray))
        {
            return false;
        }

        var stack = new Stack<QbTokenType>();
        for (var index = start; index < tokens.Count; index++)
        {
            type = tokens[index].Type;
            if (type is QbTokenType.StartStruct or QbTokenType.StartArray)
            {
                if (stack.Count >= 64)
                {
                    return false;
                }

                stack.Push(type == QbTokenType.StartStruct ? QbTokenType.EndStruct : QbTokenType.EndArray);
            }
            else if (type is QbTokenType.EndStruct or QbTokenType.EndArray)
            {
                if (stack.Count == 0 || stack.Pop() != type)
                {
                    return false;
                }

                if (stack.Count == 0)
                {
                    end = index;
                    return true;
                }
            }
            else if (type is QbTokenType.EndOfFile or QbTokenType.KeywordScript or QbTokenType.KeywordEndScript)
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsSeparator(QbTokenType type)
    {
        return type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber or QbTokenType.Comma;
    }

    private static bool TryGetCutsceneManifestPath(string path, out string? relativePath)
    {
        relativePath = null;
        var owner = new DirectoryInfo(Path.GetDirectoryName(path)!);
        var psp = owner.Parent;
        var scene = psp?.Parent;
        if (scene?.Parent?.Parent == null
            || !psp!.Name.Equals("psp", StringComparison.OrdinalIgnoreCase)
            || !scene.Parent.Name.Equals("cutscenes", StringComparison.OrdinalIgnoreCase)
            || !scene.Parent.Parent.Name.Equals("datap", StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(path).Equals(owner.Name + ".pak.psp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        relativePath = $"cutscenes/{scene.Name}/psp/{owner.Name}/{owner.Name}_scripts.qb.psp";
        return true;
    }

    private static bool TryGetSchoolDatapRoot(string path, out string? datapRoot)
    {
        datapRoot = null;
        var owner = new DirectoryInfo(Path.GetDirectoryName(path)!);
        var zones = owner.Parent;
        var worlds = zones?.Parent;
        var datap = worlds?.Parent;
        if (datap == null || !datap.Name.Equals("datap", StringComparison.OrdinalIgnoreCase)
                          || !worlds!.Name.Equals("worlds", StringComparison.OrdinalIgnoreCase)
                          || !zones!.Name.Equals("worldzones", StringComparison.OrdinalIgnoreCase)
                          || !owner.Name.Equals("z_inschool", StringComparison.OrdinalIgnoreCase)
                          || !Path.GetFileName(path).Equals("z_inschool.pak.psp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        datapRoot = datap.FullName;
        return true;
    }

    private static string? FindUniqueFile(string root, string[] directories, string fileName)
    {
        var current = root;
        foreach (var directory in directories)
        {
            var matches = Directory.EnumerateDirectories(current).Where(path =>
                Path.GetFileName(path).Equals(directory, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length != 1)
            {
                return null;
            }

            current = matches[0];
        }

        var files = Directory.EnumerateFiles(current).Where(path =>
            Path.GetFileName(path).Equals(fileName, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return files.Length == 1 ? files[0] : null;
    }

    private static uint Key(string text)
    {
        return QbChecksum.HashLower(text);
    }

    private static bool IsReadFailure(Exception ex)
    {
        return ex is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException or OverflowException or IndexOutOfRangeException
            or ObjectDisposedException or NotSupportedException;
    }

    internal sealed record Binding(
        uint SkinNameChecksum,
        string SkinEntryName,
        long SkinOffset,
        long SkinSize,
        uint SkeletonNameChecksum,
        string SkeletonEntryName,
        long SkeletonOffset,
        long SkeletonSize);

    internal sealed record PreparedBinding(Binding Ownership, Ps2Skeleton Skeleton);

    internal sealed record Map(
        ArchiveAssetBackend SourceBackend,
        string ContainerPath,
        IReadOnlyList<Binding> Bindings,
        int SkinEntryCount);

    internal readonly record struct Declaration(uint SkinKey, uint SkeletonKey);

    private readonly record struct ValueRange(int Start, int End);
}
