using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Independent legacy JSON literals pin ordering, nulls, computed fields and enum spelling.</summary>
public sealed class N64AudioReportJsonTests
{
    /// <summary>Pending reports include legacy nulls and omit every completed-only property.</summary>
    /// <param name="pinned">Whether the cue map is available.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingReportMatchesCompleteLegacyJson(bool pinned)
    {
        var report = new N64AudioPendingReport(1, "inProgress", "legacy reference scope", Identity(), pinned,
            pinned ? null : "not pinned", [Entry(N64RomAudioEntryStatus.Playable, N64RomAudioEntryKind.Effect)], 0);
        var json = JsonSerializer.Serialize(report, N64AudioReportJsonContext.CamelCase.N64AudioPendingReport);
        var reason = pinned ? "null" : "\"not pinned\"";
        var expected = $$"""
        {
          "schemaVersion": 1,
          "completionState": "inProgress",
          "scope": "legacy reference scope",
          "identity": {
            "romSha256": "rom",
            "romLength": 123,
            "runtimeProfile": {
              "bootSha256": "boot",
              "romCountryCodeRaw": 69,
              "videoClockRomOffset": 16,
              "aiRoutineSha256": "ai",
              "aiRoutineRomOffset": 32,
              "aiRoutineLength": 48,
              "mixerProfile": {
                "scope": "legacy mixer",
                "videoStandard": "ntsc",
                "videoClockHz": 48681812,
                "requestedRateHz": 22050,
                "aiDacRateDivisor": 2208,
                "aiDacRateRegisterValue": 2207,
                "aiFrequencyReturnHz": 22047
              }
            },
            "pointerSource": "pointer",
            "waveSource": "wave",
            "fxSource": "fx"
          },
          "hasPinnedCueMap": {{(pinned ? "true" : "false")}},
          "cueMapUnavailableReason": {{reason}},
          "entries": [
            {
              "id": {
                "romSha256": "rom",
                "kind": "effect",
                "index": 0,
                "cueSource": null
              },
              "name": "Effect 0",
              "status": "playable",
              "unavailableReason": null,
              "isSilentReference": false,
              "sampleRateHz": 4,
              "outputSampleFrameCount": 2,
              "encodedBytes": 9,
              "channelCount": 2,
              "effectIndex": null,
              "pointerWaveIndex": null,
              "cueBankSha256": null,
              "cueAliasRaw": null,
              "aliasStatus": null,
              "outputRelativePath": "effects/effect_0000.wav",
              "isPlayable": true,
              "durationSeconds": 0.5
            }
          ],
          "unavailableEntries": 0
        }
        """;
        Assert.Equal(expected.ReplaceLineEndings(Environment.NewLine), json);
    }

    /// <summary>Both final states preserve full legacy JSON, including empty failures and non-null cue metadata.</summary>
    /// <param name="failed">Whether one ordered failed row is retained.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompletedReportMatchesCompleteLegacyJson(bool failed)
    {
        var entry = Entry(N64RomAudioEntryStatus.UnsupportedPlayback, N64RomAudioEntryKind.Cue) with
        {
            Id = new N64RomAudioEntryId("rom", N64RomAudioEntryKind.Cue, 3, "sfx/full/path.sfx.n64"),
            Name = "Cue 3", UnavailableReason = "unsupported", IsSilentReference = true,
            SampleRateHz = 0, OutputSampleFrameCount = 0, EffectIndex = 3, PointerWaveIndex = 4,
            CueBankSha256 = "cue-bank", CueAliasRaw = 4660, AliasStatus = "resolved",
            OutputRelativePath = "cues/bank_001/record_0000.wav"
        };
        IReadOnlyList<N64AudioReportFailure> failures = failed
            ? [new N64AudioReportFailure(entry.Id, "decode failed")]
            : [];
        var state = failed ? "completedWithFailures" : "completed";
        var report = new N64AudioCompletedReport(1, state, "legacy reference scope", Identity(), true, null,
            [entry], 1, 6, failures);
        var json = JsonSerializer.Serialize(report, N64AudioReportJsonContext.CamelCase.N64AudioCompletedReport);
        var failureJson = failed
            ? """
              [
                  {
                    "id": {
                      "romSha256": "rom",
                      "kind": "cue",
                      "index": 3,
                      "cueSource": "sfx/full/path.sfx.n64"
                    },
                    "error": "decode failed"
                  }
                ]
              """
            : "[]";
        var expected = $$"""
        {
          "schemaVersion": 1,
          "completionState": "{{state}}",
          "scope": "legacy reference scope",
          "identity": {
            "romSha256": "rom",
            "romLength": 123,
            "runtimeProfile": {
              "bootSha256": "boot",
              "romCountryCodeRaw": 69,
              "videoClockRomOffset": 16,
              "aiRoutineSha256": "ai",
              "aiRoutineRomOffset": 32,
              "aiRoutineLength": 48,
              "mixerProfile": {
                "scope": "legacy mixer",
                "videoStandard": "ntsc",
                "videoClockHz": 48681812,
                "requestedRateHz": 22050,
                "aiDacRateDivisor": 2208,
                "aiDacRateRegisterValue": 2207,
                "aiFrequencyReturnHz": 22047
              }
            },
            "pointerSource": "pointer",
            "waveSource": "wave",
            "fxSource": "fx"
          },
          "hasPinnedCueMap": true,
          "cueMapUnavailableReason": null,
          "entries": [
            {
              "id": {
                "romSha256": "rom",
                "kind": "cue",
                "index": 3,
                "cueSource": "sfx/full/path.sfx.n64"
              },
              "name": "Cue 3",
              "status": "unsupportedPlayback",
              "unavailableReason": "unsupported",
              "isSilentReference": true,
              "sampleRateHz": 0,
              "outputSampleFrameCount": 0,
              "encodedBytes": 9,
              "channelCount": 2,
              "effectIndex": 3,
              "pointerWaveIndex": 4,
              "cueBankSha256": "cue-bank",
              "cueAliasRaw": 4660,
              "aliasStatus": "resolved",
              "outputRelativePath": "cues/bank_001/record_0000.wav",
              "isPlayable": false,
              "durationSeconds": null
            }
          ],
          "samplesWritten": 1,
          "unavailableEntries": 6,
          "failures": {{failureJson}}
        }
        """;
        Assert.Equal(expected.ReplaceLineEndings(Environment.NewLine), json);
    }

    /// <summary>The two closed generic converters retain every legacy named enum spelling.</summary>
    /// <param name="statusCode">An existing catalog status.</param><param name="expectedStatus">Its legacy JSON value.</param>
    /// <param name="kindCode">Either existing ID kind.</param><param name="expectedKind">Its legacy JSON value.</param>
    [Theory]
    [InlineData((int)N64RomAudioEntryStatus.Playable, "playable", (int)N64RomAudioEntryKind.Effect, "effect")]
    [InlineData((int)N64RomAudioEntryStatus.ExplicitNoPlay, "explicitNoPlay", (int)N64RomAudioEntryKind.Cue, "cue")]
    [InlineData((int)N64RomAudioEntryStatus.RuntimeStateRequired, "runtimeStateRequired", (int)N64RomAudioEntryKind.Effect, "effect")]
    [InlineData((int)N64RomAudioEntryStatus.OutsidePinnedTable, "outsidePinnedTable", (int)N64RomAudioEntryKind.Cue, "cue")]
    [InlineData((int)N64RomAudioEntryStatus.NoPinnedCueMap, "noPinnedCueMap", (int)N64RomAudioEntryKind.Effect, "effect")]
    [InlineData((int)N64RomAudioEntryStatus.PitchLimitSilenced, "pitchLimitSilenced", (int)N64RomAudioEntryKind.Cue, "cue")]
    [InlineData((int)N64RomAudioEntryStatus.OutputLimit, "outputLimit", (int)N64RomAudioEntryKind.Effect, "effect")]
    [InlineData((int)N64RomAudioEntryStatus.UnsupportedPlayback, "unsupportedPlayback", (int)N64RomAudioEntryKind.Cue, "cue")]
    [InlineData((int)N64RomAudioEntryStatus.Invalid, "invalid", (int)N64RomAudioEntryKind.Effect, "effect")]
    public void NamedEnumsRetainLegacyCamelCase(int statusCode, string expectedStatus,
        int kindCode, string expectedKind)
    {
        var status = (N64RomAudioEntryStatus)statusCode;
        var kind = (N64RomAudioEntryKind)kindCode;
        var report = new N64AudioPendingReport(1, "inProgress", "legacy reference scope", Identity(), false, null,
            [Entry(status, kind)], 0);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(report,
            N64AudioReportJsonContext.CamelCase.N64AudioPendingReport));
        var entry = Assert.Single(json.RootElement.GetProperty("entries").EnumerateArray());
        Assert.Equal(expectedStatus, entry.GetProperty("status").GetString());
        Assert.Equal(expectedKind, entry.GetProperty("id").GetProperty("kind").GetString());
    }

    /// <summary>Constructs fixed scalar provenance independently of the production ROM/catalog readers.</summary>
    private static N64RomAudioIdentity Identity() => new("rom", 123,
        new N64SoundToolsRuntimeProfile("boot", 69, 16, "ai", 32, 48,
            new N64SoundToolsMixerProfile("legacy mixer", "ntsc", 48681812, 22050, 2208, 2207, 22047)),
        "pointer", "wave", "fx");

    /// <summary>Constructs one complete fixed row so literal assertions cover nullable and computed fields.</summary>
    private static N64RomAudioEntry Entry(N64RomAudioEntryStatus status, N64RomAudioEntryKind kind) => new(
        new N64RomAudioEntryId("rom", kind, 0), "Effect 0", status, null, false, 4, 2, 9, 2,
        null, null, null, null, null, "effects/effect_0000.wav");
}
