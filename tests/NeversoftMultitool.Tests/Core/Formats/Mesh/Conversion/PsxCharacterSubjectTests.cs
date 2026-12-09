// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NameHash = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks which PlayStation supers a still picture shows as figures and which as props.</summary>
public sealed class PsxCharacterSubjectTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>A figure has a viewer row, a head part or a hips part; a turret or a control box has none.</summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="figure">Whether the file is a figure.</param>
    [Theory]
    [InlineData("henchman", true)] // A viewer row and Spidey_OcThug_Head01.
    [InlineData("mystview", true)] // A viewer row; no part is named as a head.
    [InlineData("mysterio", true)] // No viewer row and no head part: Spidey_Mysterio_Hips01.
    [InlineData("hostagef", true)] // No viewer row: Spidey_Hostage_Head01.
    [InlineData("control", false)]
    [InlineData("turret", false)]
    [InlineData("softspot", false)]
    public void AFigureHasAViewerRowAHeadOrHips(string stem, bool figure)
    {
        var native = Parse(stem);
        Assert.NotNull(native.SpiderManShell);

        Assert.Equal(figure, PsxCharacterSubject.IsFigure(native, stem + ".psx", inCharacterRoster: false));
        Assert.True(PsxCharacterSubject.IsFigure(native, stem + ".psx", inCharacterRoster: true));
    }

    /// <summary>
    ///     The rule is read from the Spider-Man tables: a character file with no such shell.bin beside it, as in every
    ///     other game, stays a figure whatever its parts.
    /// </summary>
    /// <param name="stem">The model file's name without extension.</param>
    [Theory]
    [InlineData("control")]
    [InlineData("turret")]
    public void AFileWithoutShellTablesStaysAFigure(string stem)
    {
        var native = Parse(stem) with { SpiderManShell = null };

        Assert.True(PsxCharacterSubject.IsFigure(native, stem + ".psx", inCharacterRoster: false));
    }

    /// <summary>A head is a sibling's name cut after an underscore and followed by Head01, or one of two other names.</summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="head">Whether a head part is found.</param>
    [Theory]
    [InlineData("henchman", true)]
    [InlineData("brock", true)] // Brock_Head01 beside Brock_Hips01.
    [InlineData("rhino", true)] // Spidey_Rhino_Head.
    [InlineData("swat", true)] // Spidey_Swat_Head01 beside Spidey_SWAT_ parts.
    [InlineData("mysterio", false)] // Its head is no part of its own.
    [InlineData("control", false)]
    [InlineData("turret", false)]
    public void FindsTheHeadPart(string stem, bool head)
    {
        Assert.Equal(head, PsxCharacterSubject.HasAHeadPart(Parse(stem).File));
    }

    /// <summary>
    ///     A Tony Hawk skater's head is its prefix followed by head (hawk_head beside hawk_pelvis), in a hierarchy
    ///     file and in a flat one alike: the THPS2 March prototype's hawk2.psx is version 4, the THPS1 January
    ///     prototype's hawk.psx version 3.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="stem">The model file's name without extension.</param>
    [Theory]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)", "hawk2")]
    [InlineData("Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)", "hawk")]
    public void FindsASkatersHead(string build, string stem)
    {
        var file = Parse(build, stem).File;

        Assert.Equal(new[] { NameHash.Hash("hawk_head") },
            PsxCharacterSubject.HeadParts(file).Select(mesh => file.MeshNameHashes[mesh]));
    }

    /// <summary>The hips are the part whose name ends in Hips01 or Pelvis01; rhino.psx and the props name none.</summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="hips">Whether a hips part is found.</param>
    [Theory]
    [InlineData("mysterio", true)] // Spidey_Mysterio_Hips01.
    [InlineData("mystview", true)]
    [InlineData("police", true)] // Spidey_Police_Pelvis01.
    [InlineData("rhino", false)]
    [InlineData("control", false)]
    [InlineData("turret", false)]
    [InlineData("softspot", false)]
    public void FindsTheHipsPart(string stem, bool hips)
    {
        Assert.Equal(hips, PsxCharacterSubject.HasAHipsPart(Parse(stem).File));
    }

    private PsxNativeSource Parse(string stem) => Parse(SpiderMan, stem);

    private PsxNativeSource Parse(string build, string stem)
    {
        var path = paths.FindSampleFile(build, $"{stem}.psx");
        Assert.SkipWhen(path is null, $"The original {build} disc files are unavailable.");
        var source = new FileSystemAssetSource(path);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = stem,
            SourceKind = ModelSourceKind.Psx,
            CancellationToken = TestContext.Current.CancellationToken
        });
        return Assert.IsType<PsxNativeSource>(document.NativeSource);
    }
}
