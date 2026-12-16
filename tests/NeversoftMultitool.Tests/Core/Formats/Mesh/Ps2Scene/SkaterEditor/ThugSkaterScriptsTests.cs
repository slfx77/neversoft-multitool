// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Tests.Core.Formats.Qb;
using Xunit;
using static NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The scripts of a skater editor are in several files.</summary>
public sealed class ThugSkaterScriptsTests
{
    [Fact]
    public void AFunctionIsFoundInTheFileThatHasIt()
    {
        var scripts = new ThugSkaterScripts(
        [
            QbSource.Read("master_editable_list = [ ]\nmaster_scaling_list = [ ]\nscript other\nrun\nendscript\n"),
            QbSource.Read("script hide_legs\nhide\nendscript\n")
        ]);

        var line = Assert.Single(scripts.Function(HashLower("hide_legs"))!.Lines);
        Assert.Equal(HashLower("hide"), Assert.Single(line.ToArray()).NameChecksum);
        Assert.Null(scripts.Function(HashLower("nowhere")));
    }
}
