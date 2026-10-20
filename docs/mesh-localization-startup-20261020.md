# Mesh localization startup repair — October 20

NMT now opens the native window after correcting the dependency property used
for the Models conversion button's live caption. In
`MeshConverterTab.UpdateUiState`, `Localization.Bind(ConvertButton,
ContentProperty, ...)` resolved `ContentProperty` on the containing WinUI
`UserControl`. That property is invalid for the target `Button`. The one-line
repair explicitly uses `Button.ContentProperty`; localization, checked counts,
source ownership and export behavior otherwise remain unchanged. No Shared API
or portable logic changed.

The attached native trace establishes `ArgumentException` / `E_INVALIDARG`
(`0x80070057`) at `DependencyObject.SetValue`, through Shared
`DisplayBinding.Apply:57` and NMT `MeshConverterTab.UpdateUiState:636`,
`BindScanSession` and the `MainWindow` constructor. This precedes the deferred
startup-source opening; it does not implicate DSP decoding. The no-build
diagnostic ended with stowed exception `0xc000027b`. Raw attempt 2's
`normalExit: true` is rejected as a success inference: its exit code is null,
and process disappearance does not establish normal exit. Original receipts
remain unchanged. The coordinating session removed the owned 683,514,877-byte
diagnostic dump after retaining the text trace; no dump is required by this note.

The repaired source has SHA-256
`07a59c683f20a0c6fdbe2b9d03701e22627f1f7157dffc072c3fe8d3ecab3618`,
on base `64b727e000ea67b5aa206170c6e32361223092fd` with unchanged exact Shared
`e98f885cb9a4e659680d50d58382bb49a8f2eaca`. The Windows-only Release/Full
build passed with **293 warnings, zero errors and no changed-line findings**.
Actual source/product correspondence passed for **11 documents / 22
occurrences**. Existing diagnostics remain debt. Portable tests were not repeated
for this Windows-only property-owner correction. The existing
[callable review](complexity/mesh-localization-startup-20261020.json) is unchanged.

The subsequent actual run, owned PID **71960**, reached the Audio pane with the
original two-file `fx` source and selected `fallwater` as DSP. Three inspected
captures show a nonflat one-channel waveform, both sliders visually near their
midpoint after seeking, and the retained waveform after Settings → Audio.
UIA records actual Play/Pause invocation, a visible enabled Pause state, and a
Play state after returning. Its `0:00 / 0:01` clock readings are too coarse to
establish fine clock progression, pause stability or precise seek accuracy.
The owned run closed normally with **exit 0**, process absent, no forced
termination and lease released.

- [Original waveform](../../Multitool.Shared/TestOutput/nmt-dsp-native-winapp-20261020/attempt-3/01-audio-waveform.png)
- [Visual half seek](../../Multitool.Shared/TestOutput/nmt-dsp-native-winapp-20261020/attempt-3/02-seek-half.png)
- [Return to Audio](../../Multitool.Shared/TestOutput/nmt-dsp-native-winapp-20261020/attempt-3/03-returned-audio.png)

[The scoped receipt](validation/mesh-localization-startup-20261020.json) records
exact retained paths and hashes. This qualifies the startup repair and the
listed interactions. It does not establish which decoder provider ran, human
listening, sample-level playback fidelity, precise clock/seek behavior, loop/game
mixer fidelity, source-replacement retirement, complete application acceptance or
release readiness. No conversion was performed during this GUI run.
