using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Opens the GOB container a DS command needs, whether it was handed the GOB
///     itself or its containing cartridge. Shared by the texture and mesh commands
///     because both need BOTH halves of a split asset in hand at once.
/// </summary>
internal static class NdsContainer
{
    /// <summary>Opens the direct GOB or first admitted nested GOB with child-before-parent retirement.</summary>
    /// <param name="input">The original GOB or cartridge path.</param>
    /// <returns>The caller-owned container, or null when the existing archive gates decline it.</returns>
    /// <remarks>Admission keeps its original synchronous cancellation policy. Marked failures retain their
    /// prerequisites before the parent; callers must explicitly retire that marker after the failure.</remarks>
    public static IArchiveFileSystem? Open(string input)
        => Open(input, ArchiveFileSystem.TryOpen);

    /// <summary>Applies the same admission and ownership rules to an injected root archive opener.</summary>
    /// <param name="input">The original path forwarded unchanged to the opener.</param>
    /// <param name="openArchive">Returns one owned root, or null when the path is unsupported.</param>
    /// <returns>The caller-owned GOB with its parent retained, or null after successful root retirement.</returns>
    internal static IArchiveFileSystem? Open(string input, Func<string, IArchiveFileSystem?> openArchive)
    {
        ArgumentNullException.ThrowIfNull(openArchive);
        var direct = openArchive(input);
        if (direct == null)
        {
            return null;
        }

        if (direct.Type == ArchiveAssetType.Gob)
        {
            return direct;
        }

        try
        {
            foreach (var entry in direct.Entries)
            {
                if (!entry.Name.EndsWith(".gob", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Preserve this CLI's noncancellable admission; token-aware nested callers still forward below.
                var nested = direct.TryOpenNested(entry);
                if (nested != null)
                {
                    return new OwnedArchive(nested, direct);
                }
            }
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure,
                [new ExploreArchiveOwner(direct)], "NdsContainer");
            throw;
        }

        RetireContainer(new MediaInputOwner(new ExploreArchiveOwner(direct)));
        return null;
    }

    /// <summary>Retires one ordered owner while exposing that same retry owner if cleanup fails.</summary>
    /// <param name="owner">The container's child-before-parent owner, retained until cleanup succeeds.</param>
    private static void RetireContainer(MediaInputOwner owner)
    {
        try
        {
            AssetInputRetirement.RetireOwner(owner);
        }
        catch (Exception failure)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
            throw;
        }
    }

    /// <summary>Keeps the parent cart alive for as long as the nested GOB is in use.</summary>
    private sealed class OwnedArchive(IArchiveFileSystem inner, IArchiveFileSystem owner)
        : IArchiveFileSystem
    {
        private readonly MediaInputOwner _retirement = new(new ExploreArchiveOwner(inner), new ExploreArchiveOwner(owner));

        public string DisplayPath => inner.DisplayPath;
        public string ContainerPath => inner.ContainerPath;
        public ArchiveAssetType Type => inner.Type;
        public int NestingDepth => inner.NestingDepth;
        public IArchiveFileSystem? Parent => inner.Parent;
        public IReadOnlyList<ArchiveEntry> Entries => inner.Entries;

        public byte[] ReadEntry(ArchiveEntry entry)
        {
            return inner.ReadEntry(entry);
        }

        /// <inheritdoc />
        public Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
            => inner.OpenRead(entry, cancellationToken);

        public ArchiveEntry? FindByPath(string relativePath)
        {
            return inner.FindByPath(relativePath);
        }

        public ArchiveEntry? FindByName(string basename)
        {
            return inner.FindByName(basename);
        }

        public IReadOnlyList<ArchiveEntry> FindAllByName(string basename)
        {
            return inner.FindAllByName(basename);
        }

        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry)
        {
            return inner.TryOpenNested(entry);
        }

        /// <inheritdoc />
        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry, CancellationToken cancellationToken)
            => inner.TryOpenNested(entry, cancellationToken);

        public void Dispose()
        {
            RetireContainer(_retirement);
        }
    }
}
