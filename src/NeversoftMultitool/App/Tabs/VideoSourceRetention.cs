// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

internal static class VideoSourceRetention
{
    /// <summary>Admits all archive occurrences and retains one lease before the operation can yield.</summary>
    internal static MediaInputLease Acquire(IEnumerable<SfdFileEntry> entries, BrowserSnapshot? snapshot)
    {
        ExploreSourceLifetime? retained = null;
        foreach (var entry in entries)
        {
            if (entry.Source is not ArchiveAssetSource movie)
            {
                continue;
            }

            var owner = entry.CartridgeOwner;
            if (owner is not null)
            {
                if (!ReferenceEquals(owner.Snapshot, snapshot) || retained is not null && !ReferenceEquals(retained, owner))
                {
                    throw new InvalidOperationException("The video does not belong to this cartridge scan.");
                }

                retained = owner;
            }

            if (snapshot is null || VideoPosterReference.TryCreate(snapshot.Source, movie, entry.RelativePath, owner) is null)
            {
                throw new InvalidOperationException("The video does not belong to this Explore source.");
            }
        }

        // A cartridge scan owns its folder snapshot as well as every opened cartridge in the batch.
        return retained?.AcquireLease() ?? MediaInputLease.Own(snapshot?.AcquireLease());
    }
}
