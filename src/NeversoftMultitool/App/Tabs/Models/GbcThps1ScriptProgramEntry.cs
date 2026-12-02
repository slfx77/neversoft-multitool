// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool;

public sealed class GbcThps1ScriptProgramEntry : IListEntry
{
    public required GbcThps1SpriteProgramCatalog.Program Program { get; init; }

    public int ItemIndex => Program.Index;
    public string IndexDisplay => string.Create(CultureInfo.InvariantCulture, $"#{ItemIndex:D3}");
    public string TypeDisplay => "GBC";
    public string SummaryDisplay => Program.IsNull ? "—" :
        string.Create(CultureInfo.InvariantCulture, $"{Program.Pointer.Bank:X2}:{Program.Address:X4}");
    public bool IsChildEntry => true;
}
