# VID1 soundtrack selection and THPS3 page transparency

## December 17–21 owner listening check

Allow about five minutes of the shared listening session for NMT. Use the final Windows build and the owner's usual audio output. Both folders below are relative to `Sample/Builds`.

**Before the sitting.** Record the build commit. In **Video**, use **Open folder...** to open `Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)/movies`. Select `JX_Interview01.vid`. Check that the picture advances and that **Tracks** → **Audio** offers five enabled soundtracks. If audio is unavailable, check that NMT can find FFmpeg. The original has 361 video frames at 30 fps and five 48 kHz mono tracks.

**With the owner**

1. **Compare two soundtracks.** Play the interview on the first audio track. Pause and move the seek bar to about **0:03**. Play to **0:08**. Choose the second audio track and replay the same passage, then switch back to the first. Listen for a change of voice or delivery and for the first soundtrack to return. Watch whether the returning audio and picture keep the same timing after the seek.
2. **Check stereo playback and source replacement.** Select `ATVI.vid` in the same Wii folder (48 kHz stereo). Play from the start, seek to about **0:05**, then replay from the start. Open `Tony Hawk's American Wasteland (2005-8-22, GC - Final)/movies/vid` and play `atvi.vid` (44.1 kHz stereo). Both movies run about 10.6 seconds. Listen for dropouts or lingering sound from the previous clip and watch for sound slipping against the picture.

Build commit __________ · Owner verdict (pass / issue / unable to judge) __________ · If an issue, note clip, track and time __________

## October 19 implementation and qualification

VID1 now exposes each validated, supported soundtrack to the existing Shared native
track selector. Its application adapter owns one lazily prepared bounded PCM source,
retires the previous source before reusing input, validates the selected format, and
preserves aligned seeking. Source leases survive actual process retirement. The
existing first-track default, video-only behavior, CLI and output contracts stay intact.
Waveform identity includes the exact selected track; preparation does not decode every
soundtrack up front. Actual native switching and FFmpeg listening coverage remain open.

The THPS3 rider page already distinguishes transparent palette index zero from opaque
black. Its textured materials now declare binary Mask with cutoff 0.5, and both rest
and morph adapters retain that declaration. The THPS3 thumbnail recipe advances from
v2 to v3. Positions, indices, normals, UVs, sidedness and the separate THPS2 admission
policy remain unchanged. This addresses the source alpha defect behind the reported
black polygons. A fresh production thumbnail now verifies the correction against
the retained pre-fix image using the same source, camera and 384-pixel recipe.

The final source passes Full/Release isolated portable and Windows builds, with
937 and 292 warnings respectively and zero errors. Neither build emits a diagnostic
in the eleven changed files. All 85 focused cases pass without skips: 84 synthetic
and the original actual-ROM writer case. The run binds 29 source/PDB occurrences and
the actual test-deployed/test-executed payloads. All 25 locks, 312 inherited status
records, original staging, README and exact Shared pin remain unchanged during checks.

The first portable run also passed all 85 cases. Before the first Windows build,
27 brace findings and one asynchronous cancellation finding were fixed together.
Two member-level exceptions preserve the aggregate argument name and the original
failed request while shutdown still performs actual ordered retirement. No broad
analyzer suppression was added. Existing repository diagnostics and M6 work remain.

This is component qualification, not complete Neversoft migration or release readiness.
Native interaction, gallery-cache behavior, real multi-track playback and platform
checks remain distinct acceptance gates.

[Source hashes and actual run](validation/vid1-track-selection-and-thps3-alpha-20261019.json).

The October 19 comparison uses the qualified `21e57d96` Windows payload, without
an application rebuild. It follows archive scanning, a retained BrowserSession,
preview preparation and the actual thumbnail producer. The capture completes in
4.32 seconds; producer, source owner, session and coordinator lease retire without
intervention. The opaque black areas at the hair and feet are absent in the new
image. The 243-triangle rest mesh and reconstructed first texture page remain the
parser's existing interpretation; this is not a resolved outfit, engine idle,
actor portrait or whole-format rendering-parity claim. Cache use was disabled.
The additive before/after sample is available on the local owner review at
`http://127.0.0.1:8768/#sample-nmt-rider-alpha`.
