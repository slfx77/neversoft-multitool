// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool;

public sealed class GbcThps2ScriptProgramEntry : IListEntry
{
    public required GbcThps2FrameProgramCatalog.Program Program { get; init; }

    public int ItemIndex => Program.Index;
    public string IndexDisplay => string.Create(CultureInfo.InvariantCulture, $"#{ItemIndex:D3}");
    public string TypeDisplay => "GBC";
    public string SummaryDisplay =>
        string.Create(CultureInfo.InvariantCulture, $"{Program.Source.Bank:X2}:{Program.Address:X4}");
    public bool IsChildEntry => true;
}
