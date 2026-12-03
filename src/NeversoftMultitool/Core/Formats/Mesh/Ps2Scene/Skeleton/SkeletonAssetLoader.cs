namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

/// <summary>
///     Parses a standalone skeleton uniformly from filesystem and archive-backed
///     sources. The compound entry name selects the PS2 layout; THAW's structural
///     discriminator remains authoritative for its endian-specific variants.
///     Xbox 360 and PS3 platform suffixes additionally admit only the exact
///     Project 8 / Proving Ground layout.
/// </summary>
internal static class SkeletonAssetLoader
{
    public static bool IsSkeletonFileName(string name)
    {
        return name.EndsWith(".ske", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ske.ngc", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ske.xbx", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ske.xen", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ske.ps3", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Exact skeleton-name policy for ordinary legacy Xbox/WPC/NGC mesh
    ///     rigs. Next-generation suffixes stay outside this predicate; the one
    ///     native exception is handled contextually by
    ///     <see cref="IsExplicitThawXenMeshSkeletonFileName" /> after an exact
    ///     THAW Xbox 360 skin has already been proven.
    /// </summary>
    public static bool IsExplicitMeshSkeletonFileName(string name)
    {
        return IsSkeletonFileName(name)
               && !name.EndsWith(".ske.xen", StringComparison.OrdinalIgnoreCase)
               && !name.EndsWith(".ske.ps3", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsExplicitMeshSkeletonFileName(string name, bool requireThawXen)
    {
        return requireThawXen
            ? IsExplicitThawXenMeshSkeletonFileName(name)
            : IsExplicitMeshSkeletonFileName(name);
    }

    /// <summary>
    ///     PSP corpus rigs are archive entries ending in plain <c>.ske</c>. Keep
    ///     that exact suffix separate from the broader legacy predicate so a PSP
    ///     skin can never acquire a PS2/Xbox/GameCube rig through directory-stem
    ///     inference.
    /// </summary>
    public static bool IsExplicitPspMeshSkeletonFileName(string name)
    {
        return name.EndsWith(".ske", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads a caller-selected v2 rig for a verified Wii GX mesh.</summary>
    internal static Ps2Skeleton? TryLoadExplicitWiiMeshSkeleton(string? path)
    {
        if (path?.EndsWith(".ske.ngc", StringComparison.OrdinalIgnoreCase) != true || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return ThawSkeletonFile.TryParseWii(File.ReadAllBytes(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Contextual exception for a caller that has already proven an exact THAW
    ///     Xbox 360 native skin. This deliberately does not widen the legacy mesh
    ///     predicate or admit PS3/later-generation rigs.
    /// </summary>
    public static bool IsExplicitThawXenMeshSkeletonFileName(string name)
    {
        return name.EndsWith(".ske.xen", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsExactThawXenMeshSkeleton(string name, byte[] data)
    {
        return IsExplicitThawXenMeshSkeletonFileName(name)
               && ThawSkeletonFile.IsExactBigEndianThawSkeleton(data);
    }

    /// <summary>
    ///     Exact later-generation Xen rig gate used only after a strict Project 8
    ///     or Proving Ground Xbox 360 native skin has been proven.
    /// </summary>
    public static bool IsExactLaterXenMeshSkeleton(string name, byte[] data)
    {
        return name.EndsWith(".ske.xen", StringComparison.OrdinalIgnoreCase)
               && NextGenSkeletonFile.IsNextGenSkeleton(data);
    }

    /// <summary>
    ///     Exact Project 8 PS3 mesh-rig gate used only after a strict native PS3
    ///     skin and its VRAM companion have been proven.
    /// </summary>
    public static bool IsExplicitLaterPs3MeshSkeletonFileName(string name)
    {
        return name.EndsWith(".ske.ps3", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsExactLaterPs3MeshSkeleton(string name, byte[] data)
    {
        return IsExplicitLaterPs3MeshSkeletonFileName(name)
               && NextGenSkeletonFile.IsNextGenSkeleton(data);
    }

    public static Ps2Skeleton Load(AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Parse(source.EntryName, source.ReadBytes());
    }

    public static Ps2Skeleton Parse(string entryName, byte[] data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryName);
        ArgumentNullException.ThrowIfNull(data);

        if (!IsSkeletonFileName(entryName))
        {
            throw new InvalidDataException(
                $"'{entryName}' is not a supported skeleton file " +
                "(.ske, .ske.ps2, .ske.ngc, .ske.xbx, .ske.xen, or .ske.ps3).");
        }

        var isXen = entryName.EndsWith(".ske.xen", StringComparison.OrdinalIgnoreCase);
        var isPs3 = entryName.EndsWith(".ske.ps3", StringComparison.OrdinalIgnoreCase);
        var isThawSkeleton = isXen
            ? ThawSkeletonFile.IsExactBigEndianThawSkeleton(data)
            : ThawSkeletonFile.IsThawSkeleton(data);
        if (isThawSkeleton && !isPs3)
        {
            return ThawSkeletonFile.Parse(data);
        }

        if ((isXen || isPs3) && NextGenSkeletonFile.IsNextGenSkeleton(data))
        {
            return NextGenSkeletonFile.Parse(data);
        }

        // Platform suffixes are content-gated and never fall through to the
        // permissive legacy parser. Xbox 360 accepts THAW first and the later
        // layout second; PS3 is reserved for the later layout only.
        if (isXen || isPs3)
        {
            throw new InvalidDataException(
                $"'{entryName}' is not an exact supported Xbox 360/PS3 skeleton.");
        }

        return entryName.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
            ? Ps2SkeletonFile.Parse(data)
            : SkeletonFile.Parse(data);
    }
}
