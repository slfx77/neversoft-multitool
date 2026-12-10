// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     Extract's audio route for a .dat or unnamed file, which only its bytes show to be a sound (N4a case 4): the
///     file's first bytes are read only for a checked file while Convert audio is on, never the whole file, and the
///     file goes to the audio conversion only when they are a sound the Audio view found from its bytes.
/// </summary>
public sealed class FilesAudioHeadersTests(TestPaths paths)
{
    private static readonly FilesExtractionChoices Audio = FilesExtractionChoices.Default with { ConvertAudio = true };

    /// <summary>A .dat or unnamed file shows the Audio section and is read only while Convert audio is on.</summary>
    [Fact]
    public void DatAndUnnamedFilesAreReadOnlyForConvertAudio()
    {
        var unnamed = Node("ace");
        var dat = Node("ring.dat", BrowseNodeKind.Archive);
        Assert.Equal(FilesExtractionKinds.Audio, FilesExtractionRules.KindsOf(unnamed));
        Assert.Equal(FilesExtractionKinds.Archive | FilesExtractionKinds.Audio, FilesExtractionRules.KindsOf(dat));
        Assert.False(FilesExtractionRules.NeedsFacts(unnamed, FilesExtractionChoices.Default));
        Assert.False(FilesExtractionRules.NeedsFacts(dat, FilesExtractionChoices.Default));
        Assert.True(FilesExtractionRules.NeedsFacts(unnamed, Audio));
        Assert.True(FilesExtractionRules.NeedsFacts(dat, Audio));
        Assert.False(FilesExtractionRules.NeedsFacts(Node("level.bin"), Audio));
        Assert.False(FilesExtractionRules.NeedsFacts(Node("sky", BrowseNodeKind.File, BrowseMedia.Texture), Audio));
    }

    /// <summary>Only a header that is a sound sends the file to the audio conversion; other files are copied.</summary>
    [Fact]
    public void OnlyASoundHeaderSendsTheFileToAudio()
    {
        var unnamed = Node("ace");
        var heard = new FilesFileFacts(false, 0, true);
        Assert.Equal(FilesExtractionRoute.Audio, FilesExtractionRules.Route(unnamed, Audio, heard));
        Assert.Equal(FilesExtractionRoute.Original, FilesExtractionRules.Route(unnamed, Audio, default));
        Assert.Equal(FilesExtractionRoute.Original,
            FilesExtractionRules.Route(unnamed, FilesExtractionChoices.Default, heard));
        var split = FilesExtractionRules.Split([unnamed, Node("ring.dat")], Audio,
            new Dictionary<BrowseNode, FilesFileFacts>(ReferenceEqualityComparer.Instance) { [unnamed] = heard });
        Assert.Equal([unnamed], split.Audio);
        Assert.Single(split.Originals);
    }

    /// <summary>
    ///     An unnamed file is a raw SPU-ADPCM stream only when it is whole 16-byte frames whose headers are valid; a
    ///     VAG or KVAG header passes, and a Wii DSP header must agree with the file's length.
    /// </summary>
    [Fact]
    public void UnnamedStreamsAreKnownByTheirFrames()
    {
        var frames = new byte[64];
        frames[16] = 0x4C; // filter 4, shift 12
        frames[17] = 0x06; // start and repeat
        Assert.True(FilesAudioHeaders.IsAudioHeader(frames, frames.Length, "ace"));
        Assert.False(FilesAudioHeaders.IsAudioHeader(frames, frames.Length + 1, "ace"));
        Assert.False(FilesAudioHeaders.IsAudioHeader(frames, null, "ace"));
        Assert.False(FilesAudioHeaders.IsAudioHeader(frames.AsSpan(0, 8), 8, "ace"));
        frames[32] = 0x5C; // filter 5 does not exist
        Assert.False(FilesAudioHeaders.IsAudioHeader(frames, frames.Length, "ace"));
        frames[32] = 0x0D; // nor does shift 13
        Assert.False(FilesAudioHeaders.IsAudioHeader(frames, frames.Length, "ace"));
        frames[32] = 0x00;
        frames[33] = 0x08; // nor flag 8
        Assert.False(FilesAudioHeaders.IsAudioHeader(frames, frames.Length, "ace"));
        "VAGp"u8.CopyTo(frames);
        Assert.True(FilesAudioHeaders.IsAudioHeader(frames, frames.Length, "ace"));

        var dsp = WiiDspStreamingFixture.BuildRepeated(140); // its frames' 0x11 bytes are no SPU-ADPCM headers
        Assert.True(FilesAudioHeaders.IsAudioHeader(dsp, dsp.Length, "stream"));
        Assert.False(FilesAudioHeaders.IsAudioHeader(dsp, dsp.Length + 7, "stream"));
    }

    /// <summary>A .dat is a sound only by a mobile format's magic.</summary>
    [Fact]
    public void DatSoundsAreKnownByTheirMagic()
    {
        Assert.True(FilesAudioHeaders.IsAudioHeader("MThd\0\0\0\u0006"u8, 8, "theme.dat"));
        Assert.True(FilesAudioHeaders.IsAudioHeader("#!AMR\n"u8, 6, "voice.dat"));
        Assert.True(FilesAudioHeaders.IsAudioHeader("OggS\0\u0002"u8, 6, "music.dat"));
        Assert.True(FilesAudioHeaders.IsAudioHeader("MMMD\0\0"u8, 6, "ring.dat"));
        Assert.False(FilesAudioHeaders.IsAudioHeader(new byte[64], 64, "level.dat"));
        Assert.False(FilesAudioHeaders.IsCandidateName("level.bin"));
    }

    /// <summary>
    ///     THPS3 PS2's unnamed music stream "ace" (8.6 MiB) is a sound by its first frames, and a Downhill Jam Wii
    ///     ghost file is not; neither is read past the first 4 KiB.
    /// </summary>
    [Fact]
    public void RealStreamsAreTestedFromTheirFirstBytesOnly()
    {
        var builds = paths.SampleBuildsDir ?? "";
        var music = Path.Combine(builds, "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)", "MUSIC", "MUSIC",
            "music", "ace");
        var ghost = Path.Combine(builds, "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)", "ghosts",
            "Ghost_1059779e");
        Assert.SkipWhen(!File.Exists(music) || !File.Exists(ghost), "THPS3 PS2 and Downhill Jam Wii unavailable.");
        var token = TestContext.Current.CancellationToken;

        using (var input = File.OpenRead(music))
        {
            Assert.Equal(new FilesFileFacts(false, 0, true), FilesFileProbe.Read(input, "ace", null, token));
            Assert.True(input.Position <= FilesAudioHeaders.PrefixBytes);
        }

        using (var input = File.OpenRead(ghost))
        {
            Assert.Equal(default, FilesFileProbe.Read(input, "Ghost_1059779e", null, token));
            Assert.True(input.Position <= FilesAudioHeaders.PrefixBytes);
        }
    }

    /// <summary>A made-up loose file.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="kind">Its kind.</param>
    /// <param name="media">What its name claims.</param>
    /// <returns>The node.</returns>
    private static BrowseNode Node(string name, BrowseNodeKind kind = BrowseNodeKind.File,
        BrowseMedia media = BrowseMedia.None)
    {
        var root = new BrowseNode("Root", string.Empty, BrowseClassification.Folder, null, null,
            new SourceRootOrigin("test:"));
        return new BrowseNode(name, name, new BrowseClassification(kind, media, kind == BrowseNodeKind.Archive), 1,
            root, new SourceEntryOrigin(new AssetReference("test:", name), null));
    }
}
