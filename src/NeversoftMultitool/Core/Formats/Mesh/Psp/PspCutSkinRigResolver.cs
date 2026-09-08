using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     Resolves the skin-to-skeleton relationship authored by THUG2 Remix PSP
///     CUT object records. Ownership is an exact, archive-local two-key join:
///     <c>ObjectName</c> (cifstruct) or the legacy CIF model key selects one
///     SKIN TOC member, and <c>SkeletonName</c> selects one SKE TOC member.
/// </summary>
/// <remarks>
///     This deliberately does not infer from member order, filenames, payload
///     hashes, or compatible bone counts. Cifstruct player/external objects
///     without an archive-local skeleton, object types other than
///     InternalSkinnedModel or InternalSkinnedHead, and unreferenced SKIN
///     members remain ownerless.
/// </remarks>
internal static class PspCutSkinRigResolver
{
    private static readonly uint FieldObjects = QbChecksum.HashLower("Objects");
    private static readonly uint FieldObjectName = QbChecksum.HashLower("ObjectName");
    private static readonly uint FieldType = QbChecksum.HashLower("Type");
    private static readonly uint FieldSkeletonName = QbChecksum.HashLower("SkeletonName");
    private static readonly uint TypeInternalSkinnedModel = QbChecksum.HashLower("InternalSkinnedModel");
    private static readonly uint TypeInternalSkinnedHead = QbChecksum.HashLower("InternalSkinnedHead");

    /// <summary>
    ///     Reads one physical Remix <c>.cut.psp</c>. A malformed container or
    ///     CIF/cifstruct rejects the whole map; missing, duplicate, or conflicting
    ///     declarations/targets merely leave the affected skin ownerless.
    /// </summary>
    internal static bool TryRead(string cutPath, out Map? map)
    {
        map = null;
        if (string.IsNullOrWhiteSpace(cutPath))
        {
            return false;
        }

        ArchiveAssetBackend? backend = null;
        try
        {
            var containerPath = Path.GetFullPath(cutPath);
            if (!Path.GetFileName(containerPath).EndsWith(
                    ".cut.psp", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(containerPath))
            {
                return false;
            }

            backend = ArchiveAssetBackend.TryOpenIncludingCut(containerPath);
            return backend != null && TryRead(backend, out map);
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or InvalidDataException
                                       or ArgumentException
                                       or OverflowException
                                       or NotSupportedException)
        {
            return false;
        }
        finally
        {
            backend?.FileSystem.Dispose();
        }
    }

    internal static bool TryRead(ArchiveAssetBackend backend, out Map? map)
    {
        ArgumentNullException.ThrowIfNull(backend);
        map = null;
        string containerPath;
        try
        {
            containerPath = Path.GetFullPath(backend.ArchivePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return false;
        }

        if (backend.Type != ArchiveAssetType.Cut
            || backend.FileSystem.NestingDepth != 0
            || !Path.GetFileName(containerPath).EndsWith(
                ".cut.psp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return TryBuildMap(
            backend,
            containerPath,
            backend.Entries,
            backend.ReadEntryBytes,
            out map);
    }

    private static bool TryBuildMap(
        ArchiveAssetBackend sourceBackend,
        string containerPath,
        IReadOnlyList<ArchiveEntry> entries,
        Func<ArchiveEntry, byte[]> readEntry,
        out Map? map)
    {
        map = null;

        var skinEntryCount = entries.Count(static entry =>
            entry.Name.EndsWith(".skin.psp", StringComparison.OrdinalIgnoreCase));
        var skeletonEntryCount = entries.Count(static entry =>
            entry.Name.EndsWith(".ske", StringComparison.OrdinalIgnoreCase));
        if (skinEntryCount == 0)
        {
            // Remix also ships camera-only/legacy-CIF CUTs. They establish no
            // skin ownership, but are still a valid empty ownership domain.
            map = new Map(sourceBackend, containerPath, [], 0, skeletonEntryCount, 0, 0, 0);
            return true;
        }

        var cifStructEntries = entries.Where(static entry =>
                entry.Name.EndsWith(".cif2", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var legacyCifEntries = entries.Where(static entry =>
                entry.Name.EndsWith(".cif", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (cifStructEntries.Length + legacyCifEntries.Length != 1)
        {
            return false;
        }

        List<Declaration> declarations;
        if (cifStructEntries.Length == 1)
        {
            if (!TryReadPayload(readEntry, cifStructEntries[0], out var cifPayload)
                || !TryReadCifStructDeclarations(cifPayload, out declarations))
            {
                return false;
            }
        }
        else if (!TryReadPayload(readEntry, legacyCifEntries[0], out var cifPayload)
                 || !TryReadLegacyCifDeclarations(cifPayload, out declarations))
        {
            return false;
        }

        var skinEntries = entries.Where(static entry =>
                entry.Crc != 0
                && entry.Name.EndsWith(".skin.psp", StringComparison.OrdinalIgnoreCase))
            .GroupBy(static entry => entry.Crc)
            .ToDictionary(static group => group.Key, static group => group.ToArray());
        var skeletonEntries = entries.Where(static entry =>
                entry.Crc != 0
                && entry.Name.EndsWith(".ske", StringComparison.OrdinalIgnoreCase))
            .GroupBy(static entry => entry.Crc)
            .ToDictionary(static group => group.Key, static group => group.ToArray());

        var skinDeclarations = declarations
            .Where(declaration => skinEntries.ContainsKey(declaration.SkinNameChecksum))
            .ToArray();
        var declarationGroups = skinDeclarations
            .GroupBy(static declaration => declaration.SkinNameChecksum)
            .ToDictionary(static group => group.Key, static group => group.ToArray());

        var bindings = new List<Binding>();
        foreach (var (skinKey, declarationGroup) in declarationGroups)
        {
            // One object declaration and one target of each kind are required.
            // Even byte-identical duplicate members cannot establish ownership.
            if (declarationGroup.Length != 1
                || !declarationGroup[0].HasSupportedType
                || declarationGroup[0].SkeletonNameChecksum is not { } skeletonKey
                || !skinEntries.TryGetValue(skinKey, out var matchingSkins)
                || matchingSkins.Length != 1
                || !skeletonEntries.TryGetValue(skeletonKey, out var matchingSkeletons)
                || matchingSkeletons.Length != 1)
            {
                continue;
            }

            var skin = matchingSkins[0];
            var skeleton = matchingSkeletons[0];
            bindings.Add(new Binding(
                skinKey,
                skin.Name,
                skin.Offset,
                skin.Size,
                skeletonKey,
                skeleton.Name,
                skeleton.Offset,
                skeleton.Size));
        }

        bindings.Sort(static (left, right) => left.SkinOffset.CompareTo(right.SkinOffset));
        var declaredSkinKeys = declarations.Select(static declaration => declaration.SkinNameChecksum)
            .ToHashSet();
        map = new Map(
            sourceBackend,
            containerPath,
            bindings.AsReadOnly(),
            skinEntryCount,
            skeletonEntryCount,
            skinDeclarations.Length,
            skinDeclarations.Count(static declaration => declaration.SkeletonNameChecksum is > 0),
            entries.Count(entry =>
                entry.Name.EndsWith(".skin.psp", StringComparison.OrdinalIgnoreCase)
                && !declaredSkinKeys.Contains(entry.Crc)));
        return true;
    }

    private static bool TryReadPayload(
        Func<ArchiveEntry, byte[]> readEntry,
        ArchiveEntry entry,
        out byte[] payload)
    {
        payload = [];
        try
        {
            payload = readEntry(entry);
            return payload.LongLength == entry.Size;
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or InvalidDataException
                                       or EndOfStreamException
                                       or ArgumentException
                                       or OverflowException
                                       or ObjectDisposedException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryReadCifStructDeclarations(
        ReadOnlySpan<byte> payload,
        out List<Declaration> declarations)
    {
        declarations = [];
        List<QbStructBuffer.Component> components;
        try
        {
            components = QbStructBuffer.Parse(payload);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        var objectFields = components.Where(component => component.NameChecksum == FieldObjects)
            .ToArray();
        if (objectFields.Length != 1
            || objectFields[0].Value is not QbStructBuffer.Array objects)
        {
            return false;
        }

        declarations = new List<Declaration>(objects.Elements.Count);
        foreach (var value in objects.Elements)
        {
            if (value is not List<QbStructBuffer.Component> fields
                || !TryReadOptionalName(fields, FieldObjectName, out var skinKey)
                || !TryReadOptionalName(fields, FieldType, out var typeKey)
                || !TryReadOptionalName(fields, FieldSkeletonName, out var skeletonKey))
            {
                return false;
            }

            if (skinKey is > 0)
            {
                declarations.Add(new Declaration(
                    skinKey.Value,
                    IsSupportedType(typeKey),
                    skeletonKey));
            }
        }

        return true;
    }

    private static bool TryReadLegacyCifDeclarations(
        ReadOnlySpan<byte> payload,
        out List<Declaration> declarations)
    {
        declarations = [];
        if (payload.Length < 8
            || BinaryPrimitives.ReadUInt32LittleEndian(payload) != 1)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(payload[4..]);
        if (count < 0 || payload.Length != 8L + count * 20L)
        {
            return false;
        }

        declarations = new List<Declaration>(count);
        for (var index = 0; index < count; index++)
        {
            var record = payload.Slice(8 + index * 20, 20);
            var skinKey = BinaryPrimitives.ReadUInt32LittleEndian(record[4..]);
            var skeletonKey = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
            if (skinKey != 0)
            {
                declarations.Add(new Declaration(
                    skinKey,
                    true,
                    skeletonKey == 0 ? null : skeletonKey));
            }
        }

        return true;
    }

    internal static bool TryResolve(
        string cutPath,
        uint skinNameChecksum,
        out Binding? binding)
    {
        binding = null;
        if (!TryRead(cutPath, out var map))
        {
            return false;
        }

        return TryResolve(map!, skinNameChecksum, out binding);
    }

    internal static bool TryResolve(
        Map map,
        uint skinNameChecksum,
        out Binding? binding)
    {
        ArgumentNullException.ThrowIfNull(map);
        binding = null;
        var matches = map.Bindings.Where(candidate =>
                candidate.SkinNameChecksum == skinNameChecksum)
            .Take(2)
            .ToArray();
        if (matches.Length != 1)
        {
            return false;
        }

        binding = matches[0];
        return true;
    }

    internal static bool TryResolve(
        string cutPath,
        string skinEntryName,
        out Binding? binding)
    {
        binding = null;
        if (string.IsNullOrWhiteSpace(skinEntryName)
            || !TryRead(cutPath, out var map))
        {
            return false;
        }

        var matches = map!.Bindings.Where(candidate =>
                string.Equals(candidate.SkinEntryName, skinEntryName,
                    StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        if (matches.Length != 1)
        {
            return false;
        }

        binding = matches[0];
        return true;
    }

    /// <summary>
    ///     Turns one proven ownership edge into a parsed rig only when the map,
    ///     selected SKIN entry, and SKE member all belong to the same CUT and
    ///     every positive source palette ordinal fits that rig.
    /// </summary>
    internal static bool TryPrepare(
        ArchiveAssetBackend backend,
        ArchiveEntry skinEntry,
        PspGeMeshFile mesh,
        Map map,
        out PreparedBinding? prepared)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(skinEntry);
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(map);
        prepared = null;

        string backendPath;
        try
        {
            backendPath = Path.GetFullPath(backend.ArchivePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return false;
        }

        if (backend.Type != ArchiveAssetType.Cut
            || backend.FileSystem.NestingDepth != 0
            || !ReferenceEquals(map.SourceBackend, backend)
            || !string.Equals(
                map.ContainerPath, backendPath, StringComparison.OrdinalIgnoreCase)
            || !backend.Entries.Any(candidate => ReferenceEquals(candidate, skinEntry))
            || !TryResolve(map, skinEntry.Crc, out var ownership)
            || ownership == null
            || skinEntry.Offset != ownership.SkinOffset
            || skinEntry.Size != ownership.SkinSize
            || !string.Equals(
                skinEntry.Name, ownership.SkinEntryName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var skeletonMatches = backend.Entries.Where(entry =>
                entry.Crc == ownership.SkeletonNameChecksum
                && entry.Offset == ownership.SkeletonOffset
                && entry.Size == ownership.SkeletonSize
                && string.Equals(
                    entry.Name, ownership.SkeletonEntryName, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        if (skeletonMatches.Length != 1)
        {
            return false;
        }

        try
        {
            var skeletonBytes = backend.ReadEntryBytes(skeletonMatches[0]);
            if (!SkeletonAssetLoader.IsExplicitPspMeshSkeletonFileName(
                    ownership.SkeletonEntryName)
                || !PspCutSkeletonFile.TryParse(
                    skeletonBytes, out var skeleton))
            {
                return false;
            }

            if (!HasCompleteCompatibleJointRange(mesh, skeleton.Bones.Length)
                || !XbxGeometryWriter.CanEmitExplicitSkin(
                    mesh.Scene, skeleton, 1f))
            {
                return false;
            }

            prepared = new PreparedBinding(ownership, skeleton);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or EndOfStreamException
                                       or ArgumentException
                                       or OverflowException
                                       or IndexOutOfRangeException
                                       or ObjectDisposedException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool HasCompleteCompatibleJointRange(PspGeMeshFile mesh, int boneCount)
    {
        if (boneCount <= 0 || mesh.Summary.WeightedVertexCount <= 0)
        {
            return false;
        }

        var foundPositive = false;
        foreach (var sector in mesh.Scene.Sectors)
        {
            foreach (var primitive in sector.Meshes)
            {
                foreach (var vertex in primitive.Vertices)
                {
                    if (!vertex.HasSkinData)
                    {
                        continue;
                    }

                    var positiveCount = 0;
                    if (!IsCompatibleLane(vertex.BoneIndex0, vertex.BoneWeight0, boneCount, ref positiveCount)
                        || !IsCompatibleLane(vertex.BoneIndex1, vertex.BoneWeight1, boneCount, ref positiveCount)
                        || !IsCompatibleLane(vertex.BoneIndex2, vertex.BoneWeight2, boneCount, ref positiveCount)
                        || !IsCompatibleLane(vertex.BoneIndex3, vertex.BoneWeight3, boneCount, ref positiveCount)
                        || !IsCompatibleLane(vertex.BoneIndex4, vertex.BoneWeight4, boneCount, ref positiveCount)
                        || !IsCompatibleLane(vertex.BoneIndex5, vertex.BoneWeight5, boneCount, ref positiveCount)
                        || !IsCompatibleLane(vertex.BoneIndex6, vertex.BoneWeight6, boneCount, ref positiveCount)
                        || !IsCompatibleLane(vertex.BoneIndex7, vertex.BoneWeight7, boneCount, ref positiveCount))
                    {
                        return false;
                    }

                    foundPositive |= positiveCount > 0;
                }
            }
        }

        return foundPositive;
    }

    private static bool IsCompatibleLane(
        int joint,
        float weight,
        int boneCount,
        ref int positiveCount)
    {
        if (!float.IsFinite(weight) || weight < 0f)
        {
            return false;
        }

        if (weight.Equals(0f))
        {
            return true;
        }

        positiveCount++;
        return positiveCount <= 4 && joint >= 0 && joint < boneCount;
    }

    private static bool TryReadOptionalName(
        IReadOnlyList<QbStructBuffer.Component> fields,
        uint fieldChecksum,
        out uint? value)
    {
        value = null;
        var matches = fields.Where(field => field.NameChecksum == fieldChecksum)
            .Take(2)
            .ToArray();
        if (matches.Length == 0)
        {
            return true;
        }

        if (matches.Length != 1
            || !matches[0].IsNameValue
            || matches[0].Value is not uint name)
        {
            return false;
        }

        value = name == 0 ? null : name;
        return true;
    }

    private static bool IsSupportedType(uint? typeNameChecksum)
    {
        return typeNameChecksum is { } type
               && (type == TypeInternalSkinnedModel || type == TypeInternalSkinnedHead);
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

    internal sealed record PreparedBinding(
        Binding Ownership,
        Ps2Skeleton Skeleton);

    /// <summary>
    ///     One structurally valid CUT ownership map. The counters retain the
    ///     proof boundary: declarations without an exact local target are counted
    ///     but never promoted to bindings.
    /// </summary>
    internal sealed record Map(
        ArchiveAssetBackend SourceBackend,
        string ContainerPath,
        IReadOnlyList<Binding> Bindings,
        int SkinEntryCount,
        int SkeletonEntryCount,
        int SkinDeclarationCount,
        int SkeletonDeclarationCount,
        int UnreferencedSkinEntryCount)
    {
        internal int MissingSkeletonDeclarationCount =>
            SkinDeclarationCount - SkeletonDeclarationCount;

        internal int UnresolvedSkeletonDeclarationCount =>
            SkeletonDeclarationCount - Bindings.Count;
    }

    private readonly record struct Declaration(
        uint SkinNameChecksum,
        bool HasSupportedType,
        uint? SkeletonNameChecksum);
}
