// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Which kind of executable the engine search found for a model source, nearest folder first.</summary>
internal enum PsxEngineExecutable
{
    /// <summary>No executable in the folders searched, so the engine that plays the file is not known.</summary>
    None,

    /// <summary>A PlayStation executable: the boot file SYSTEM.CNF names, or one PS-X EXE name in the folder.</summary>
    PlayStation,

    /// <summary>
    ///     A console port's main executable: 1ST_READ.BIN (Dreamcast), default.xbe (Xbox) or SpideyPC.exe (Windows).
    /// </summary>
    Port
}
