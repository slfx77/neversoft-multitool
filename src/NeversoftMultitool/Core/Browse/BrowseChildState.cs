// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>Whether a node's children are known; only a level with loaded children can be entered.</summary>
internal enum BrowseChildState
{
    /// <summary>Nothing has been read; files and unopened archives stay here.</summary>
    NotLoaded,

    /// <summary>An open is in progress (archives from step 3, containers from step 5).</summary>
    Loading,

    /// <summary>The children are listed and sorted.</summary>
    Loaded,

    /// <summary>Opening failed; <see cref="BrowseNode.FailureReason" /> says why.</summary>
    Failed
}
