// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>The Files name classifier: media first, and an archive name is an archive only when no media rule claims it.</summary>
public sealed class BrowseClassifierTests
{
    /// <summary>
    ///     The classifier with a texture rule standing in for the Textures view's rule, which lives in the GUI build:
    ///     the same PS2 and PSP IMG suffixes, PSX, GBA carts and Aspyr's PC .dat images.
    /// </summary>
    internal static readonly BrowseClassifier WithTextureRule = new([TextureNames]);

    private static readonly BrowseClassifier CoreOnly = new();

    [Fact]
    public void WadIsArchive()
    {
        Assert.Equal(new BrowseClassification(BrowseNodeKind.Archive, BrowseMedia.None, true),
            CoreOnly.Classify("CD.WAD"));
    }

    [Fact]
    public void PkrIsArchive()
    {
        Assert.Equal(BrowseNodeKind.Archive, CoreOnly.Classify("test.pkr").Kind);
    }

    [Fact]
    public void PsxIsModelAndTexture()
    {
        var classification = WithTextureRule.Classify("bits.psx");
        Assert.Equal(BrowseNodeKind.File, classification.Kind);
        Assert.Equal(BrowseMedia.Model | BrowseMedia.Texture, classification.Media);
    }

    [Fact]
    public void RleIsBitmap()
    {
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Bitmap, false),
            CoreOnly.Classify("legal.rle"));
    }

    /// <summary>B1: a worldzone PAK is a level file with an archive name, not an unopened archive.</summary>
    [Fact]
    public void WorldzonePakIsLevelFileWithArchiveName()
    {
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Level, true),
            CoreOnly.Classify("z_ho.pak.ps2"));
    }

    /// <summary>Step 7: a RenderWare world is a model file, so a single click shows it in the 3D preview.</summary>
    [Fact]
    public void BspIsModel()
    {
        var classification = CoreOnly.Classify("level.bsp");
        Assert.Equal(BrowseNodeKind.File, classification.Kind);
        Assert.Equal(BrowseMedia.Model, classification.Media);
    }

    [Fact]
    public void ObjectDdmIsNotModel()
    {
        Assert.Equal(BrowseMedia.None, CoreOnly.Classify("level_o.ddm").Media);
        Assert.Equal(BrowseMedia.Model, CoreOnly.Classify("level.ddm").Media);
    }

    [Fact]
    public void QbIsScript()
    {
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Script, false),
            CoreOnly.Classify("game.qb"));
    }

    [Fact]
    public void UnknownNameIsFile()
    {
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.None, false),
            CoreOnly.Classify("readme.txt"));
    }

    /// <summary>The classifier reads names only: a path that does not exist classifies without an exception.</summary>
    [Fact]
    public void ClassifyReadsNoFile()
    {
        var missing = Path.Combine(Path.GetTempPath(), "nmt-files-" + Guid.NewGuid().ToString("N"), "CD.WAD");
        Assert.False(File.Exists(missing));
        Assert.Equal(BrowseNodeKind.Archive, CoreOnly.Classify(missing).Kind);
    }

    /// <summary>B1: a PS2 IMG texture resolves to the ".img" archive extension but is a texture file.</summary>
    [Fact]
    public void ImgPs2IsTextureFile()
    {
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Texture, true),
            WithTextureRule.Classify("skater.img.ps2"));
    }

    /// <summary>B1: the PSP IMG spelling behaves the same.</summary>
    [Fact]
    public void ImgPspIsTextureFile()
    {
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Texture, true),
            WithTextureRule.Classify("skater.img.psp"));
    }

    /// <summary>B1: an Aspyr PC .dat image ("blackimg.dat") is a texture, though .dat is an archive extension.</summary>
    [Fact]
    public void PcDatImageIsTexture()
    {
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Texture, true),
            WithTextureRule.Classify("blackimg.dat"));
    }

    /// <summary>B1: a GBA cart is a texture source that double-click can still try to open as a cart.</summary>
    [Fact]
    public void GbaCartIsTextureSource()
    {
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Texture, true),
            WithTextureRule.Classify("THPS2.gba"));
    }

    /// <summary>
    ///     A Wii effects bank is a sound file whose name ends like a GameCube PAK; the Audio rule claims it, so Assets
    ///     lists its sounds instead of failing to open an archive. A real PAK of the same folder stays an archive.
    /// </summary>
    [Fact]
    public void WiiEffectsBankIsAudioFileWithArchiveName()
    {
        var classifier = new BrowseClassifier([FilesAudioFiles.NameRule]);
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Audio, true),
            classifier.Classify("sounds/pak/z_Love_sfx.pak.ngc"));
        Assert.Equal(BrowseNodeKind.Archive, classifier.Classify("pak/qb.pak.ngc").Kind);
    }

    /// <summary>
    ///     Each retail language's Proving Ground Wii stream index is a sound file; the WAD beside it keeps its name.
    /// </summary>
    [Fact]
    public void WiiStreamIndexIsAudioFile()
    {
        var classifier = new BrowseClassifier([FilesAudioFiles.NameRule]);
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Audio, false),
            classifier.Classify("streams/streamsnef.hdp"));
        Assert.Equal(BrowseMedia.None, classifier.Classify("streams/streamsned.hdp").Media);
        Assert.Equal(BrowseNodeKind.Archive, classifier.Classify("streams/streamsn.wad").Kind);
    }

    /// <summary>
    ///     The wave bank an N64 ROM's carve names is a sound file standing for the ROM's sounds; the ROM stays an
    ///     archive and the carve's other raw audio stays a plain file.
    /// </summary>
    [Fact]
    public void N64WaveBankIsAudioFileAndRomStaysArchive()
    {
        var classifier = new BrowseClassifier([FilesAudioFiles.NameRule]);
        Assert.Equal(new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Audio, false),
            classifier.Classify("audio/000.wbk.n64"));
        Assert.Equal(BrowseMedia.None, classifier.Classify("audio/001.bin").Media);
        Assert.Equal(BrowseNodeKind.Archive, classifier.Classify("Tony Hawk's Pro Skater (USA).z64").Kind);
    }

    /// <summary>Folders in the argument are ignored, with either separator.</summary>
    [Fact]
    public void OnlyTheLastSegmentIsClassified()
    {
        Assert.Equal(CoreOnly.Classify("bits.psx"), CoreOnly.Classify("levels\\sub/bits.psx"));
    }

    [Fact]
    public void NullRuleIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new BrowseClassifier([null!]));
    }

    /// <summary>The test's stand-in for the Textures view's name rule.</summary>
    /// <param name="name">A file name.</param>
    /// <returns>Texture for the names the stand-in claims.</returns>
    private static BrowseMedia TextureNames(string name)
    {
        string[] suffixes = [".psx", ".img.ps2", ".img.psp", ".tex.ps2", ".gba"];
        return suffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) ||
               Thps4PcDatImageFile.IsCandidateFileName(name)
            ? BrowseMedia.Texture
            : BrowseMedia.None;
    }
}
