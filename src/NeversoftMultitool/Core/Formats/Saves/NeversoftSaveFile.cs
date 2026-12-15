// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>A decoded save: the summary the game's load menu shows, and the saved data.</summary>
/// <param name="Header">The file's header.</param>
/// <param name="Summary">The fields of the summary.</param>
/// <param name="Data">The fields of the saved data.</param>
internal sealed record NeversoftSaveFile(NeversoftSaveHeader Header, IReadOnlyList<QbStructBuffer.Component> Summary,
    IReadOnlyList<QbStructBuffer.Component> Data)
{
    /// <summary>Decodes a save.</summary>
    /// <param name="file">The whole file.</param>
    /// <param name="names">The name tables of the game that wrote it.</param>
    /// <exception cref="InvalidDataException">The file is not such a save, is damaged, or was written with other name tables.</exception>
    internal static NeversoftSaveFile Read(ReadOnlySpan<byte> file, QbStructNameTables names)
    {
        var header = NeversoftSaveHeader.TryRead(file)
                     ?? throw new InvalidDataException("The file is not a save this reader knows, or it is damaged: its header does not match its data.");
        return new NeversoftSaveFile(header, QbStructBuffer.Parse(header.Summary(file), names),
            QbStructBuffer.Parse(header.Data(file), names));
    }
}
