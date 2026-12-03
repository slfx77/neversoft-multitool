// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool;

public sealed class GbcThps2ScriptFileEntry : ScriptFileEntry, IListEntry
{
    public string VersionDisplay => "GBC";
    public int NodeCount => CachedParsedFile?.Programs.Count ?? 0;
    public string NodeCountDisplay => NodeCount == 0 ? "" : NodeCount.ToString(CultureInfo.InvariantCulture);
    public bool IsChildEntry => false;

    internal GbcThps2FrameProgramCatalog? CachedParsedFile { get; private set; }

    internal GbcThps2FrameProgramCatalog ReadCatalog(CancellationToken token) =>
        CachedParsedFile ??= ScriptAssetParser.ParseGbcThps2(Source, token);
}
