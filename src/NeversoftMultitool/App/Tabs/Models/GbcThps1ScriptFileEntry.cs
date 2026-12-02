// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool;

public sealed class GbcThps1ScriptFileEntry : ScriptFileEntry, IListEntry
{
    public string VersionDisplay => "GBC";
    public int NodeCount => CachedParsedFile?.Programs.Count ?? 0;
    public string NodeCountDisplay => NodeCount == 0 ? "" : NodeCount.ToString(CultureInfo.InvariantCulture);
    public bool IsChildEntry => false;

    internal GbcThps1SpriteProgramCatalog? CachedParsedFile { get; private set; }

    internal GbcThps1SpriteProgramCatalog ReadCatalog(CancellationToken token) =>
        CachedParsedFile ??= ScriptAssetParser.ParseGbcThps1(Source, token);
}
