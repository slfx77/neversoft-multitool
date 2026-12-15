// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>A function's or an inline script's text, split into lines.</summary>
/// <param name="Source">The file it comes from.</param>
/// <param name="Defaults">What stands after the name on the first line: the parameters a call can leave out.</param>
/// <param name="Lines">The lines of the body.</param>
internal sealed record QbScriptBody(Thps3ProQb Source, ReadOnlyMemory<QbToken> Defaults, IReadOnlyList<ReadOnlyMemory<QbToken>> Lines)
{
    /// <summary>Whether a line of the script starts with a call of this name.</summary>
    internal bool Calls(uint name) =>
        Lines.Any(line => line.Span is [{ Type: QbTokenType.Name } first, ..] && first.NameChecksum == name);
}
