# Shared palette and selected-cue source adoption

Qualified on the canonical NMT checkout, October 20: all 80 portable cases /
42 methods pass; the Windows Release build passes with 293 warnings / 0 errors
and zero findings on the changed code. Native GUI and listening acceptance remain open.
All six milestones and TB1-TB6 remain open at application/program scope.

MascotCapsuleTexture now delegates indexed lookup to the existing Shared
PixelBuffers.ExpandIndexedRgba kernel. The compatibility overload remains; the
writer forwards its existing cancellation token. BMP parsing, row orientation,
index-zero alpha, hidden RGB, palette immutability and malformed manual-record
behavior remain local. The old per-pixel expansion body is removed. NMT adopts
exact Shared e98f885cb9a4e659680d50d58382bb49a8f2eaca: parent f35c58a9 plus only
the canonical qualified PixelBuffers blob. Canonical Shared main/index were not
changed by creating that compatibility checkpoint. The historical 52 Shared cases
retain their original source; they are not rerun or relabeled here.

Selected VAB/KAT cues now borrow the exact bank and sheet sources instead of
requiring their complete managed arrays. One Shared bank snapshot validates and
retains the complete admitted input; its original cursor closes before fresh cue
resolution. The existing cue parser, VAB tone/pitch mapping, KAT direct/full-bank
fallback and bounded selected-sample writers retain their interpretations and
output names. Source cancellation and failed input retirement propagate; ordinary
post-capture cue/decoder failures retain the previous null-result policy.
Retirement is projected after snapshot cleanup has published every failure marker.
The existing uncapped preparation overload is preserved; the new capped overload
retains the former array-extent admission without allocating that array.

The source path uses fixed capture/decoder windows, a bounded VAB metadata prefix
and parsed cue/sample metadata. Temporary disk remains proportional to the bank
and any forward-only sheet; custom ReadBytes-only source backends can still
materialize their compatibility input. This is not a process-memory bound. GAX
ROM buffering and cue-sheet batch buffering remain separate implementation gaps.
Public byte APIs, CLI options/defaults and dependency versions are unchanged.

The five-class affected cohort declares 80 cases / 42 methods, including 37 new
cases: 11 palette-adapter cases and 26 source-cue cases. It covers literal PCM,
complete WAV parity, fresh tone/rate/index resolution, fragmented/forward reads,
stable captured input, limits, failure identity and source-last retirement retries.
No unchanged DSP, N64 or Shared kernel cohort is repeated.

[Callable source review](complexity/palette-cue-source-adoption-20261020.json)
records changed/new callable hashes, variables, costs and assumptions. The
declaration extractor records known empty-collection grammar recovery sites; its
output is not a compiler syntax pass. Any source edit invalidates its affected
review/binding. Native GUI playback, human listening, real-game rendering, full
corpus/platform validation, licensing/distribution and release acceptance remain
open. No GUI is launched for this component.

## Scoped qualification

Portable Media Full203 warnings /0 errors and application Full313/0 were retained.
Tests Full643/0 retains five exact xUnit1051 exceptions for deliberately exercising
the preserved non-cancellable overload; raw test quality is false, zero actionable
findings remain under that explicit source/site/hash-bound policy. No diagnostic
was suppressed and no compatibility assertion was removed.

The first actual run passed78/80. Both new failures expected a requested read
size at most8 for limit8; Shared deliberately requests9 to detect one overflow byte.
The correction requires exactly9, preserving both cases and every other assertion.
The test-only rebuild succeeded, but its wrapper rejected a manifest changed while
root launched the still-finalizing helper. That original guard rejection is retained.
A separate final-source guard, actual executable-source binding and exact diagnostic
policy admitted the compiled product without another rebuild or a replacement
successful build receipt. All80 cases then passed,0 failed/0 skipped, in0.651 seconds.

Portable correspondence binds14 source documents /23 executable occurrences.
Windows Full293/0 in200.15 seconds binds10 documents /20 occurrences with zero
changed-source findings. The postbuild WinUI review found no introduced UI issue:
cue preparation remains on the existing background worker, retaining source leases,
generation checks, cancellation and native playback ownership. No XAML, binding,
localization, control or navigation design changes were introduced.

Builds and portable tests are component evidence, not native playback, human listening,
complete migration, platform publication or release acceptance. Historical failed
receipts remain under canonical Shared TestOutput/nmt-palette-cue-streaming-20261020.

[Source-bound qualification](validation/palette-cue-source-qualification-20261020.json) records implementation checkpoint e90c444c and the exact retained evidence.
