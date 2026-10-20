# Bounded OTA synthesis candidate

**SOURCE ONLY — UNBUILT / UNEXECUTED.** Original source checkpoint:
`794157b6cb685a4b4288dad8cbd114a5c9d49dc3`; exact Shared pin:
`15d3458e67a4feb407f10175684ff40049069606`. Scope is `NokiaOtaAudio.cs`,
its existing synthetic test file, this note and the
[scoped callable review](complexity/ota-bounded-synthesis-20261020.json).
Both source paths were clean and both new docs absent before authoring. No SDK,
discovery, tests, native/GUI, resource/queue, corpus/payload, Shared/pin, index,
staging, mailbox or commit action was performed.

Normal GUI and CLI OTA conversion still converge through the existing audio
operation and mobile adapter. Conversion previously called public `Synthesize`
and retained every PCM sample before writing. The ten-minute limit permits
13,230,000 mono samples, or 26,460,000 PCM bytes. Conversion now supplies exact
signed samples to existing pinned Shared `WaveExporter.WritePcm16Blocks`, using
one reusable buffer of at most 32,768 samples / 65,536 bytes. No new Shared API,
decoder, transaction, source opening or ownership framework is introduced.

One note-range waveform helper feeds both APIs. It retains the original gain,
frequency, note-relative phase, attack/release ramp and `Math.Round` expression.
Public `Synthesize(Timeline)` still allocates and returns its complete array;
its original per-note validation and supplied write order remain. Unsorted or
overlapping public notes therefore retain later audible writes, and silent
tails do not erase earlier samples. Only the private conversion producer uses
the ordered, contiguous notes created by unchanged `ReadTimeline`; its note
index advances through the sequence rather than restarting for every block.

Conversion parses and validates the complete timeline before output admission.
The original format, ten-minute and 65,536-note limits remain. The existing
output-path preparation, private GUID `.wav` stage, overwrite move, catch filter,
error result, synthesis notice and final stage cleanup remain. The borrowed
stage stream closes before publication. Waveform evaluation now takes place
inside that private stage; any failure reaches cleanup before destination
publication. Public cancellation and source-ownership contracts are unchanged.
The existing caller's encoded array and input materialization remain outside
the PCM scratch claim.

After unchanged timeline parsing, conversion is O(N + S) time for N notes and
S output frames. Producer scratch is O(min(S,32768)); existing timeline storage
is O(N), and Shared writer/runtime/filesystem state is separate. Public arbitrary
overlap synthesis remains O(S + N + A), where A sums all audible note lengths,
with its O(S) returned array. These are source-level bounds, not measured process
memory or performance results.

The existing 18 synthetic cases / 13 methods remain unchanged. Seven new cases
in four methods produce a declared total of 25 / 17: three articulation cases
compare complete WAV output and independent boundary/phase sample words; two
real operation cases retain prepared-source bypass and exercise failed
publication cleanup; one warmed calling-thread allocation assertion uses
1,270,080 frames with input allocated beforehand and immediate deletion of its
2,540,204-byte WAV; and one independent sample vector checks arbitrary public
note order, overlaps and silent tails. The allocation assertion is authored,
not executed. Corpus-dependent OTA coverage is outside this slice.

Static review covers only the six changed/new runtime callables, four new test
methods and two nested test callbacks. Existing source outside the declared
runtime edits and all original test bodies/helpers are preserved after line
ending normalization. The candidate still needs its own portable runtime/test
Full builds, focused execution and source binding. Earlier Xbox qualification
remains evidence for its actual prior compiler inputs; it does not qualify OTA.
