using System.Text;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>
///     Pins the complete loose, non-GBA video inventory without transcoding it.
///     Each supported suffix is admitted through the same bounded content probe
///     or native parser used by the application; a filename alone is never
///     enough for this corpus gate. Representative decoder/ffmpeg tests remain
///     responsible for pixel and conversion fidelity.
/// </summary>
public sealed class VideoCorpusRecognitionTests(TestPaths paths, ITestOutputHelper output)
{
    private const int ExpectedNonGbaBuildCount = 62;
    private const int ExpectedGbaBuildCount = 7;
    private const int ExpectedNonGbaFileCount = 637_412;
    private const int ExpectedBaselineBuildCount = 50;
    private const int ExpectedBaselineFileCount = 625_673;
    private const int ExpectedAcceptedCount = 3_969;

    // Keep the original baseline manifest byte-for-byte while scanning the
    // expanded corpus. None of the existing content acceptance/rejection counts
    // are widened, weakened or replaced by the additional inventory assertions.
    // Keeping the detailed manifest beside the gate makes a corpus change show
    // exactly which build, family, or rejection reason moved. This deliberately
    // records the measured 3,969 content-approved inputs rather than preserving
    // the stale 3,962 documentation total.
    private const string ExpectedBaselineManifest =
        """
        scope|builds=50|files=625673|candidates=3993
        accepted|Bik/BinkFourCc=1688|BikXen/BinkFourCc=1062|Pmf/PsmfExactSizeIdentity=334|Pss/MpegProgramStreamPackHeader=147|Sfd/MpegProgramStreamPackHeader=63|Smo/Thps4PcSmoProfile=47|Str/StrCompleteFrameProbe=331|Tgr/BinkFourCc=27|Vid1/Vid1Parser=270|total=3969
        rejected|Bik/InvalidBinkFourCc=1|Str/DreamcastAfsArchive=1|Str/NonVideoOrUnrecognizedStr=3|total=5
        excluded|Ppv/ForeignDemoDiscWtcPpv=14|Vlc/ForeignDemoDiscVlc=5|total=19
        build|Apocalypse (1998-11-17, PSX - Final)|A:Str=33
        build|Spider-Man (2000-2-18, PSX - Prototype)|A:Str=7
        build|Spider-Man (2000-2-4, PSX - Prototype)|A:Str=6|R:Str=1|X:Ppv=14,Vlc=5
        build|Spider-Man (2000-4-29, PSX - Prototype)|A:Str=12
        build|Spider-Man (2000-6-12, PSX - Prototype)|A:Str=23
        build|Spider-Man (2000-9-1, PSX - Final)|A:Str=23
        build|Spider-Man (2001-2-14, DC - Prototype)|A:Sfd=28|R:Str=1
        build|Spider-Man (2001-9-17, PC - Final)|A:Bik=997
        build|Spider-Man 2 - Enter Electro (2001-8-14, PSX - Prototype)|A:Str=39
        build|Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)|A:Str=38
        build|Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)|A:Str=39
        build|Tony Hawk's American Wasteland (2005-10-29, X360 - Final)|A:BikXen=26
        build|Tony Hawk's American Wasteland (2005-8-22, GC - Final)|A:Vid1=8
        build|Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)|A:Pss=27
        build|Tony Hawk's American Wasteland (2006-2-6, PC - Final)|A:Bik=27|R:Bik=1
        build|Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)|A:Vid1=261
        build|Tony Hawk's Pro Skater (1999-4-9, PSX - Prototype)|A:Str=1
        build|Tony Hawk's Pro Skater (1999-9-29, PSX - Final)|A:Str=26
        build|Tony Hawk's Pro Skater 2 (2000-11-15, DC - Final)|A:Sfd=35
        build|Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)|A:Str=3
        build|Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)|A:Str=8
        build|Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)|A:Str=33|R:Str=1
        build|Tony Hawk's Pro Skater 2X (2001-11-15, Xbox - Final)|A:Bik=58
        build|Tony Hawk's Pro Skater 3 (2001-10-22, PS2 - Final)|A:Pss=28
        build|Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)|A:Str=19
        build|Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)|A:Str=21
        build|Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)|A:Pss=26
        build|Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)|A:Smo=47,Tgr=27
        build|Tony Hawk's Project 8 (2006-10-14, PSP - Final)|A:Pmf=155
        build|Tony Hawk's Project 8 (2006-10-5, PS3 - Final)|A:BikXen=169
        build|Tony Hawk's Project 8 (2006-11-7, X360 - Final)|A:BikXen=169
        build|Tony Hawk's Project 8 (2006-9-21, PS2 - Final)|A:Bik=183
        build|Tony Hawk's Project 8 (2007-2-16, PSP - Rev1)|A:Pmf=155
        build|Tony Hawk's Proving Ground (2007-10-16, Wii - Final)|A:Bik=120,Vid1=1
        build|Tony Hawk's Proving Ground (2007-8-30, X360 - Final)|A:BikXen=344
        build|Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)|A:BikXen=354
        build|Tony Hawk's Proving Ground (2007-9-3, PS2 - Final)|A:Bik=120
        build|Tony Hawk's Underground (2003-10-2, PS2 - Final)|A:Pss=45
        build|Tony Hawk's Underground 2 (2004-10-4, Xbox - Final)|A:Bik=22
        build|Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)|A:Pss=21|R:Str=1
        build|Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)|A:Pmf=24
        build|Tony Hawks Underground 2 (2004-10-4, Windows - Final)|A:Bik=161
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|DD/QUITSCRN.VLC|Vlc|ForeignDemoDiscVlc
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|DD/RESET.VLC|Vlc|ForeignDemoDiscVlc
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|MOVIES/COVDISC.VLC|Vlc|ForeignDemoDiscVlc
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|MOVIES/COVDISCT.VLC|Vlc|ForeignDemoDiscVlc
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|MOVIES/COVDISCW.VLC|Vlc|ForeignDemoDiscVlc
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/FE/FE.PPV|Ppv|ForeignDemoDiscWtcPpv
        reject|Spider-Man (2000-2-4, PSX - Prototype)|WTC/FE/INTRO.STR|Str|NonVideoOrUnrecognizedStr
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/COMMON.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/CPUCARS/BRICPU.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/CPUCARS/ST4CPU.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/CPUCARS/V6CPU.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/DRUMBEAT.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/DRUMMENU.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/PITSND_E.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/PITSND_F.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/PITSND_G.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/PITSND_I.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/PITSND_S.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/SPOTC/GTO.PPV|Ppv|ForeignDemoDiscWtcPpv
        exclude|Spider-Man (2000-2-4, PSX - Prototype)|WTC/SOUNDS/TOURC/156.PPV|Ppv|ForeignDemoDiscWtcPpv
        reject|Spider-Man (2001-2-14, DC - Prototype)|SPEECH.STR|Str|DreamcastAfsArchive
        reject|Tony Hawk's American Wasteland (2006-2-6, PC - Final)|Installed/program files/Aspyr Media, Inc/THAW/Game/data/streams/bik/mad.bik|Bik|InvalidBinkFourCc
        reject|Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)|BMX/FE.STR|Str|NonVideoOrUnrecognizedStr
        reject|Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)|DATAP/anims/anl_bat.anr.str|Str|NonVideoOrUnrecognizedStr
        """;

    // Independently counted additions, all scanned by this gate rather than
    // excluded to preserve a historical fifty-build pass. Zero loose video
    // candidates is NOT a proof about opaque resources inside these carriers.
    // Mobile prerecorded-video applicability has separate complete source/
    // resource audits linked from docs/formats/mobile-parity.md. GBC's newly
    // imported ROMs have no such applicability claim here.
    private static readonly IReadOnlyDictionary<string, int> ExpectedAdditionalBuildFileCounts =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["Tony Hawk's American Wasteland (J2ME - Variants)"] = 796,
            ["Tony Hawk's Downhill Jam (J2ME - Variants)"] = 6_720,
            ["Tony Hawk's Pro Skater (GBC - Variants)"] = 4,
            ["Tony Hawk's Pro Skater (N-Gage - Variants)"] = 39,
            ["Tony Hawk's Pro Skater 2 (GBC - Variants)"] = 4,
            ["Tony Hawk's Pro Skater 3 (GBC - Variants)"] = 4,
            ["Tony Hawk's Pro Skater 4 (J2ME - Variants)"] = 78,
            ["Tony Hawk's Pro Skater 4 (Zodiac - Variants)"] = 6,
            ["Tony Hawk's Project 8 (J2ME - Variants)"] = 1_354,
            ["Tony Hawk's Proving Ground (J2ME - Variants)"] = 2_476,
            ["Tony Hawk's Underground (J2ME - Variants)"] = 230,
            ["Tony Hawk's Underground Level Pack (J2ME - Variants)"] = 28
        };

    private static readonly HashSet<string> UnclassifiedConventionalVideoSuffixes =
        new([".mp4", ".mpg", ".mpeg", ".avi", ".wmv", ".mov", ".3gp", ".3g2", ".webm", ".mkv"],
            StringComparer.OrdinalIgnoreCase);

    private static readonly string[] ExpectedExcludedGbaBuilds =
    [
        "Tony Hawk's American Sk8land (2005-10-18, GBA - Final)",
        "Tony Hawk's Downhill Jam (2006-11-7, GBA - Final)",
        "Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)",
        "Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)",
        "Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)",
        "Tony Hawk's Underground (2003-10-27, GBA - Final)",
        "Tony Hawk's Underground 2 (2004-10-4, GBA - Final)"
    ];

    [CorpusFact]
    public void NonGbaCorpus_AllVideoCandidatesMatchContentGatedManifest()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var allBuilds = Directory.EnumerateDirectories(paths.SampleBuildsDir!)
            .OrderBy(static path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();
        var gbaBuilds = allBuilds.Where(static path => IsGbaBuild(Path.GetFileName(path))).ToArray();
        var nonGbaBuilds = allBuilds.Where(static path => !IsGbaBuild(Path.GetFileName(path))).ToArray();

        Assert.Equal(ExpectedGbaBuildCount, gbaBuilds.Length);
        Assert.Equal(ExpectedExcludedGbaBuilds, gbaBuilds.Select(static path => Path.GetFileName(path)));
        Assert.Equal(ExpectedNonGbaBuildCount, nonGbaBuilds.Length);

        var additionalBuilds = nonGbaBuilds
            .Where(static path => ExpectedAdditionalBuildFileCounts.ContainsKey(Path.GetFileName(path)))
            .ToArray();
        Assert.Equal(ExpectedAdditionalBuildFileCounts.Keys.Order(StringComparer.Ordinal),
            additionalBuilds.Select(static path => Path.GetFileName(path)));
        var baselineBuildCount = nonGbaBuilds.Length - additionalBuilds.Length;
        Assert.Equal(ExpectedBaselineBuildCount, baselineBuildCount);

        var results = new List<VideoCandidateResult>();
        var fileCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var fileCount = 0;
        foreach (var buildPath in nonGbaBuilds)
        {
            var buildName = Path.GetFileName(buildPath);
            var buildFileCount = 0;
            foreach (var file in Directory.EnumerateFiles(buildPath, "*", SearchOption.AllDirectories))
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                fileCount++;
                buildFileCount++;
                if (ExpectedAdditionalBuildFileCounts.ContainsKey(buildName))
                {
                    Assert.False(UnclassifiedConventionalVideoSuffixes.Contains(Path.GetExtension(file)),
                        $"New conventional video candidate requires explicit classification: {file}");
                }

                var result = Classify(buildName, buildPath, file);
                if (result != null)
                {
                    results.Add(result);
                }
            }

            fileCounts.Add(buildName, buildFileCount);
        }

        // A concurrently added/removed tree must not produce a seemingly
        // current all-corpus result from a stale directory snapshot.
        Assert.Equal(allBuilds, Directory.EnumerateDirectories(paths.SampleBuildsDir!)
            .Order(StringComparer.Ordinal).ToArray());

        output.WriteLine(BuildManifest(nonGbaBuilds.Length, fileCount, results));
        foreach (var (build, expectedFiles) in ExpectedAdditionalBuildFileCounts.OrderBy(
                     static pair => pair.Key, StringComparer.Ordinal))
        {
            Assert.Equal(expectedFiles, fileCounts[build]);
            var candidates = results.Where(result => result.Build == build).ToArray();
            output.WriteLine($"additional|{build}|files={fileCounts[build]}|routedVideoCandidates={candidates.Length}");
            Assert.Empty(candidates);
        }

        var baselineFileCount = fileCounts
            .Where(static pair => !ExpectedAdditionalBuildFileCounts.ContainsKey(pair.Key))
            .Sum(static pair => pair.Value);
        Assert.Equal(ExpectedBaselineFileCount, baselineFileCount);
        var baselineResults = results
            .Where(static result => !ExpectedAdditionalBuildFileCounts.ContainsKey(result.Build)).ToArray();
        var baselineManifest = BuildManifest(baselineBuildCount, baselineFileCount, baselineResults);

        Assert.Equal(ExpectedNonGbaFileCount, fileCount);
        Assert.Equal(3_993, results.Count);
        Assert.Equal(ExpectedAcceptedCount, results.Count(static result => result.Disposition == Disposition.Accepted));
        Assert.Equal(5, results.Count(static result => result.Disposition == Disposition.Rejected));
        Assert.Equal(19, results.Count(static result => result.Disposition == Disposition.ExcludedForeign));

        var foreign = results.Where(static result => result.Disposition == Disposition.ExcludedForeign).ToArray();
        Assert.All(foreign, static result =>
        {
            Assert.Equal("Spider-Man (2000-2-4, PSX - Prototype)", result.Build);
            Assert.True(result.Family switch
            {
                VideoFamily.Ppv => result.RelativePath.StartsWith("WTC/", StringComparison.OrdinalIgnoreCase),
                VideoFamily.Vlc => result.RelativePath.StartsWith("DD/", StringComparison.OrdinalIgnoreCase)
                                   || result.RelativePath.StartsWith("MOVIES/", StringComparison.OrdinalIgnoreCase),
                _ => false
            });
            Assert.False(FfmpegVideoFormats.IsFfmpegVideo(result.Path));
        });

        Assert.Equal(ExpectedBaselineManifest.ReplaceLineEndings("\n"), baselineManifest);
    }

    private static VideoCandidateResult? Classify(string build, string buildPath, string path)
    {
        var fileName = Path.GetFileName(path);
        var relativePath = Path.GetRelativePath(buildPath, path).Replace('\\', '/');

        if (fileName.EndsWith(".bik.xen", StringComparison.OrdinalIgnoreCase))
        {
            return ProbeBink(VideoFamily.BikXen, build, relativePath, path);
        }

        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".bik" => ProbeBink(VideoFamily.Bik, build, relativePath, path),
            ".pmf" => ProbePmf(build, relativePath, path),
            ".tgr" => ProbeBink(VideoFamily.Tgr, build, relativePath, path),
            ".smo" => ProbeSmo(build, relativePath, path),
            ".sfd" => ProbeMpeg(VideoFamily.Sfd, build, relativePath, path),
            ".pss" => ProbeMpeg(VideoFamily.Pss, build, relativePath, path),
            ".vid" => ProbeVid1(build, relativePath, path),
            ".str" => ProbeStr(build, relativePath, path),
            ".ppv" => Result(VideoFamily.Ppv, build, relativePath, path,
                Disposition.ExcludedForeign, "ForeignDemoDiscWtcPpv"),
            ".vlc" => Result(VideoFamily.Vlc, build, relativePath, path,
                Disposition.ExcludedForeign, "ForeignDemoDiscVlc"),
            _ => null
        };
    }

    private static VideoCandidateResult ProbeBink(
        VideoFamily family,
        string build,
        string relativePath,
        string path)
    {
        return FfmpegVideoFormats.IsBink(path)
            ? Result(family, build, relativePath, path, Disposition.Accepted, "BinkFourCc")
            : Result(family, build, relativePath, path, Disposition.Rejected, "InvalidBinkFourCc");
    }

    private static VideoCandidateResult ProbePmf(string build, string relativePath, string path)
    {
        return FfmpegVideoFormats.IsPsmf(path)
            ? Result(VideoFamily.Pmf, build, relativePath, path, Disposition.Accepted, "PsmfExactSizeIdentity")
            : Result(VideoFamily.Pmf, build, relativePath, path, Disposition.Rejected, "InvalidPsmfIdentity");
    }

    private static VideoCandidateResult ProbeSmo(string build, string relativePath, string path)
    {
        return FfmpegVideoFormats.IsThps4PcSmo(path)
            ? Result(VideoFamily.Smo, build, relativePath, path, Disposition.Accepted, "Thps4PcSmoProfile")
            : Result(VideoFamily.Smo, build, relativePath, path, Disposition.Rejected, "InvalidSmoProfile");
    }

    private static VideoCandidateResult ProbeMpeg(
        VideoFamily family,
        string build,
        string relativePath,
        string path)
    {
        return MpegProgramStreamProbe.HasPackHeader(path)
            ? Result(family, build, relativePath, path, Disposition.Accepted, "MpegProgramStreamPackHeader")
            : Result(family, build, relativePath, path, Disposition.Rejected, "MissingMpegPackHeader");
    }

    private static VideoCandidateResult ProbeVid1(string build, string relativePath, string path)
    {
        return Vid1VideoConverter.TryProbe(path, out _, out _)
            ? Result(VideoFamily.Vid1, build, relativePath, path, Disposition.Accepted, "Vid1Parser")
            : Result(VideoFamily.Vid1, build, relativePath, path, Disposition.Rejected, "Vid1ParserRejected");
    }

    private static VideoCandidateResult ProbeStr(string build, string relativePath, string path)
    {
        if (StrConverter.Probe(path) != null)
        {
            return Result(VideoFamily.Str, build, relativePath, path, Disposition.Accepted, "StrCompleteFrameProbe");
        }

        try
        {
            var data = File.ReadAllBytes(path);
            if (data.Length >= 4 && data[0] == 'A' && data[1] == 'F' && data[2] == 'S' && data[3] == 0)
            {
                return Result(VideoFamily.Str, build, relativePath, path, Disposition.Rejected, "DreamcastAfsArchive");
            }

            if (!StrDemuxer.IsStrFile(data))
            {
                return Result(VideoFamily.Str, build, relativePath, path, Disposition.Rejected,
                    "NonVideoOrUnrecognizedStr");
            }

            return Result(VideoFamily.Str, build, relativePath, path, Disposition.Rejected,
                StrDemuxer.CountFrames(data) == 0 ? "NoCompleteStrFrames" : "StrProbeRejected");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Result(VideoFamily.Str, build, relativePath, path, Disposition.Rejected,
                $"ReadFailure:{exception.GetType().Name}");
        }
    }

    private static VideoCandidateResult Result(
        VideoFamily family,
        string build,
        string relativePath,
        string path,
        Disposition disposition,
        string reason)
    {
        return new VideoCandidateResult(family, build, relativePath, path, disposition, reason);
    }

    private static string BuildManifest(int buildCount, int fileCount,
        IReadOnlyCollection<VideoCandidateResult> results)
    {
        var builder = new StringBuilder();
        builder.Append("scope|builds=").Append(buildCount)
            .Append("|files=").Append(fileCount)
            .Append("|candidates=").Append(results.Count).AppendLine();

        AppendSummary(builder, "accepted", results, Disposition.Accepted);
        AppendSummary(builder, "rejected", results, Disposition.Rejected);
        AppendSummary(builder, "excluded", results, Disposition.ExcludedForeign);

        foreach (var build in results.GroupBy(static result => result.Build)
                     .OrderBy(static group => group.Key, StringComparer.Ordinal))
        {
            builder.Append("build|").Append(build.Key);
            AppendBuildDisposition(builder, build, Disposition.Accepted, "A");
            AppendBuildDisposition(builder, build, Disposition.Rejected, "R");
            AppendBuildDisposition(builder, build, Disposition.ExcludedForeign, "X");
            builder.AppendLine();
        }

        foreach (var result in results
                     .Where(static result => result.Disposition != Disposition.Accepted)
                     .OrderBy(static result => result.Build, StringComparer.Ordinal)
                     .ThenBy(static result => result.RelativePath, StringComparer.Ordinal))
        {
            builder.Append(result.Disposition == Disposition.Rejected ? "reject" : "exclude")
                .Append('|').Append(result.Build)
                .Append('|').Append(result.RelativePath)
                .Append('|').Append(result.Family)
                .Append('|').Append(result.Reason)
                .AppendLine();
        }

        return builder.ToString().TrimEnd().ReplaceLineEndings("\n");
    }

    private static void AppendSummary(
        StringBuilder builder,
        string label,
        IEnumerable<VideoCandidateResult> results,
        Disposition disposition)
    {
        var selected = results.Where(result => result.Disposition == disposition).ToArray();
        builder.Append(label);
        foreach (var group in selected
                     .GroupBy(static result => (result.Family, result.Reason))
                     .OrderBy(static group => group.Key.Family)
                     .ThenBy(static group => group.Key.Reason, StringComparer.Ordinal))
        {
            builder.Append('|').Append(group.Key.Family).Append('/').Append(group.Key.Reason)
                .Append('=').Append(group.Count());
        }

        builder.Append("|total=").Append(selected.Length).AppendLine();
    }

    private static void AppendBuildDisposition(
        StringBuilder builder,
        IEnumerable<VideoCandidateResult> build,
        Disposition disposition,
        string label)
    {
        var groups = build.Where(result => result.Disposition == disposition)
            .GroupBy(static result => result.Family)
            .OrderBy(static group => group.Key)
            .ToArray();
        if (groups.Length == 0)
        {
            return;
        }

        builder.Append('|').Append(label).Append(':');
        builder.AppendJoin(',', groups.Select(static group => $"{group.Key}={group.Count()}"));
    }

    private static bool IsGbaBuild(string buildName)
    {
        return buildName.Contains(", GBA -", StringComparison.Ordinal);
    }

    private enum VideoFamily
    {
        Bik,
        BikXen,
        Pmf,
        Ppv,
        Pss,
        Sfd,
        Smo,
        Str,
        Tgr,
        Vid1,
        Vlc
    }

    private enum Disposition
    {
        Accepted,
        Rejected,
        ExcludedForeign
    }

    private sealed record VideoCandidateResult(
        VideoFamily Family,
        string Build,
        string RelativePath,
        string Path,
        Disposition Disposition,
        string Reason);
}