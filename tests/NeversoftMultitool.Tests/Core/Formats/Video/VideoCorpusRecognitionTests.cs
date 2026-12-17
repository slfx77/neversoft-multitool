using System.Text;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>
///     Runs the application's own bounded content probes and native parsers over every loose video
///     candidate in the non-GBA corpus and pins what they decide: accepted, rejected or excluded,
///     per build, family and reason. A filename alone is never enough for this gate.
///     Representative decoder/ffmpeg tests remain responsible for pixel and conversion fidelity.
///     <para>
///         What is pinned is the application's behaviour, never the corpus's inventory. How many
///         builds exist and how many files each holds is CorpusTool's business (its verify verb
///         and Sample/Catalog manifests); until 2026-09-21 this gate also pinned those counts, so
///         adding any build, even one with no video in it, broke a test of code that had not
///         changed. A new build now matters here only through the video candidates it brings.
///     </para>
/// </summary>
public sealed class VideoCorpusRecognitionTests(TestPaths paths, ITestOutputHelper output)
{
    private const string Thps4DemoHost = "Kelly Slater's Pro Surfer (2002-8-8, PS2 - Final)";
    private const string Thps4DemoBuild = "Tony Hawk's Pro Skater 4 (2002-8-8, PS2 - Demo)";
    // Project 8 on the PS2 gained 43 movies when its archive was unpacked again in full (2026-12-17).
    private const int ExpectedCandidateCount = 4_063;
    private const int ExpectedAcceptedCount = 4_039;

    // Keeping the detailed manifest beside the gate makes a change show exactly which
    // build, family, or rejection reason moved. A build appears here only when it holds
    // video candidates.
    private const string ExpectedManifest =
        """
        scope|candidates=4063
        accepted|Bik/BinkFourCc=1731|BikXen/BinkFourCc=1062|Pmf/PsmfExactSizeIdentity=334|Pss/MpegProgramStreamPackHeader=174|Sfd/MpegProgramStreamPackHeader=63|Smo/Thps4PcSmoProfile=47|Str/StrCompleteFrameProbe=331|Tgr/BinkFourCc=27|Vid1/Vid1Parser=270|total=4039
        rejected|Bik/InvalidBinkFourCc=1|Str/DreamcastAfsArchive=1|Str/NonVideoOrUnrecognizedStr=3|total=5
        excluded|Ppv/ForeignDemoDiscWtcPpv=14|Vlc/ForeignDemoDiscVlc=5|total=19
        build|Apocalypse (1998-10-13, PSX - Final)|A:Str=33
        build|Disney's Extreme Skate Adventure (2003-6-30, PS2 - Final)|A:Pss=26
        build|Spider-Man (1999-12-15, PSX - Prototype)|A:Str=7
        build|Spider-Man (2000-2-4, PSX - Prototype)|A:Str=6|R:Str=1|X:Ppv=14,Vlc=5
        build|Spider-Man (2000-4-29, PSX - Prototype)|A:Str=12
        build|Spider-Man (2000-6-12, PSX - Prototype)|A:Str=23
        build|Spider-Man (2000-9-1, PSX - Final)|A:Str=23
        build|Spider-Man (2001-1-16, DC - Prototype)|A:Sfd=28|R:Str=1
        build|Spider-Man (2001-8-20, PC - Final)|A:Bik=997
        build|Spider-Man 2 - Enter Electro (2001-8-13, PSX - Prototype)|A:Str=39
        build|Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)|A:Str=38
        build|Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)|A:Str=39
        build|Tony Hawk's American Wasteland (2005-10-29, X360 - Final)|A:BikXen=26
        build|Tony Hawk's American Wasteland (2005-8-22, GC - Final)|A:Vid1=8
        build|Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)|A:Pss=27
        build|Tony Hawk's American Wasteland (2006-3-1, PC - Final)|A:Bik=27|R:Bik=1
        build|Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)|A:Vid1=261
        build|Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)|A:Str=1
        build|Tony Hawk's Pro Skater (1999-8-22, PSX - Final)|A:Str=26
        build|Tony Hawk's Pro Skater 2 (2000-10-11, DC - Final)|A:Sfd=35
        build|Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)|A:Str=3
        build|Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)|A:Str=8
        build|Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)|A:Str=33|R:Str=1
        build|Tony Hawk's Pro Skater 2X (2001-11-3, Xbox - Final)|A:Bik=58
        build|Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)|A:Pss=28
        build|Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)|A:Str=19
        build|Tony Hawk's Pro Skater 4 (2002-8-8, PS2 - Demo)|A:Pss=1
        build|Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)|A:Str=21
        build|Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)|A:Pss=26
        build|Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)|A:Smo=47,Tgr=27
        build|Tony Hawk's Project 8 (2006-10-15, PSP - Final)|A:Pmf=155
        build|Tony Hawk's Project 8 (2006-10-6, PS3 - Final)|A:BikXen=169
        build|Tony Hawk's Project 8 (2006-11-7, X360 - Final)|A:BikXen=169
        build|Tony Hawk's Project 8 (2006-9-22, PS2 - Final)|A:Bik=226
        build|Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)|A:Pmf=155
        build|Tony Hawk's Proving Ground (2007-10-16, Wii - Final)|A:Bik=120,Vid1=1
        build|Tony Hawk's Proving Ground (2007-8-30, X360 - Final)|A:BikXen=344
        build|Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)|A:BikXen=354
        build|Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)|A:Bik=120
        build|Tony Hawk's Underground (2003-10-2, PS2 - Final)|A:Pss=45
        build|Tony Hawk's Underground 2 (2004-10-5, PC - Final)|A:Bik=161
        build|Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)|A:Pss=21|R:Str=1
        build|Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)|A:Bik=22
        build|Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)|A:Pmf=24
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
        reject|Spider-Man (2001-1-16, DC - Prototype)|SPEECH.STR|Str|DreamcastAfsArchive
        reject|Tony Hawk's American Wasteland (2006-3-1, PC - Final)|Installed/program files/Aspyr Media, Inc/THAW/Game/data/streams/bik/mad.bik|Bik|InvalidBinkFourCc
        reject|Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)|BMX/FE.STR|Str|NonVideoOrUnrecognizedStr
        reject|Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)|DATAP/anims/anl_bat.anr.str|Str|NonVideoOrUnrecognizedStr
        """;

    private static readonly HashSet<string> UnclassifiedConventionalVideoSuffixes =
        new([".mp4", ".mpg", ".mpeg", ".avi", ".wmv", ".mov", ".3gp", ".3g2", ".webm", ".mkv"],
            StringComparer.OrdinalIgnoreCase);

    [CorpusFact]
    public void NonGbaCorpus_AllVideoCandidatesMatchContentGatedManifest()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        // GBA cartridges are single ROM images with no loose files to probe.
        var builds = Directory.EnumerateDirectories(paths.SampleBuildsDir!)
            .Where(static path => !IsGbaBuild(Path.GetFileName(path)))
            .OrderBy(static path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();

        var results = new List<VideoCandidateResult>();
        foreach (var directory in builds)
        {
            var buildName = Path.GetFileName(directory);
            var buildPath = directory;
            if (buildName.Equals(Thps4DemoHost, StringComparison.OrdinalIgnoreCase))
            {
                buildPath = Path.Combine(directory, "THPS4");
                Assert.True(File.Exists(Path.Combine(buildPath, "SLUS_205.04")), "Missing the original THPS4 demo executable.");
                buildName = Thps4DemoBuild;
            }
            else if (buildName.StartsWith("Kelly Slater's Pro Surfer (", StringComparison.OrdinalIgnoreCase) ||
                     buildName.StartsWith("Shaun Palmer's Pro Snowboarder (", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var candidatesBefore = results.Count;
            var conventional = new List<string>();
            foreach (var file in Directory.EnumerateFiles(buildPath, "*", SearchOption.AllDirectories))
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                if (UnclassifiedConventionalVideoSuffixes.Contains(Path.GetExtension(file)))
                {
                    conventional.Add(file);
                }

                var result = Classify(buildName, buildPath, file);
                if (result != null)
                {
                    results.Add(result);
                }
            }

            // A build in which the application recognises no video at all (mobile packages,
            // cartridges) must not be hiding a conventional container it was never taught about.
            // Zero loose candidates is NOT a proof about opaque resources inside such carriers;
            // docs/formats/mobile-parity.md links the separate mobile audits.
            if (results.Count == candidatesBefore)
            {
                Assert.True(conventional.Count == 0,
                    $"New conventional video candidate requires explicit classification: {string.Join(", ", conventional)}");
            }
        }

        var manifest = BuildManifest(results);
        output.WriteLine(manifest);

        Assert.Equal(ExpectedCandidateCount, results.Count);
        Assert.Equal(ExpectedAcceptedCount, results.Count(static result => result.Disposition == Disposition.Accepted));
        Assert.Equal(5, results.Count(static result => result.Disposition == Disposition.Rejected));
        Assert.Equal(19, results.Count(static result => result.Disposition == Disposition.ExcludedForeign));
        var demoMovie = Assert.Single(results, static result => result.Build == Thps4DemoBuild);
        Assert.Equal("MOVIES/NSLOGO.PSS", demoMovie.RelativePath);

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

        Assert.Equal(ExpectedManifest.ReplaceLineEndings("\n"), manifest);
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

    private static string BuildManifest(IReadOnlyCollection<VideoCandidateResult> results)
    {
        var builder = new StringBuilder();
        builder.Append("scope|candidates=").Append(results.Count).AppendLine();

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
