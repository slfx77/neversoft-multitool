// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>What a node of the Files tree is; it decides whether the node is a level the person can enter.</summary>
internal enum BrowseNodeKind
{
    /// <summary>A folder of the opened folder, or a folder inside an opened archive.</summary>
    Folder,

    /// <summary>An archive (WAD, PRE, PKR, ZIP, disc image and others) whose name no media rule claims.</summary>
    Archive,

    /// <summary>A file with several members, such as a PSX with its textures; listed from step 5.</summary>
    Container,

    /// <summary>Any other file, including a file with an archive name that a media rule claims.</summary>
    File,

    /// <summary>One member of a container; listed from step 5.</summary>
    Member
}
