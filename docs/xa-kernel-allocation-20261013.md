# XA decoder scratch allocation

`XaDecoder.DecodeSoundGroup` now uses fixed stack scratch and constant unit order.
The same kernel serves XA playback, STR audio, and existing conversion paths.
Nibble interpretation, predictor arithmetic, carried double history, rounding,
clipping, mono order and stereo interleaving are unchanged. No Shared API or pin
changes are required; the consumer retains `8e7fe705633ae390a5d8cc657ba3fdddcb800bf8`.

## Measured result

The actual predecessor and successor portable DLLs were measured with the same
typed-delegate probe, input bytes, runtime and preallocated caller state. Each
layout has 1,024 warmup groups followed by seven measurements of 4,096 groups.

| Scope | Predecessor | Successor |
| --- | ---: | ---: |
| Managed scratch bytes per group, mono | 1,424 | 0 |
| Managed scratch bytes per group, stereo | 1,424 | 0 |
| Exact PCM and every group's predictor-history hashes | Reference | Identical |

These figures measure allocations on the calling thread inside the kernel loop,
not whole-playback memory or total application allocation. Wall times are retained
as diagnostics only; the contended workstation does not establish a speedup.
The input covers all filter/range pairs, signed nibbles, nonzero source offsets,
prefixed output, fractional predictor history and saturation.

The predecessor payload SHA-256 is
`495F151DB1AB3C825AF414DA772F57D03B2BD6E8B0AD9288A971D6354BBF7B26`;
the successor is
`1CF7C909FA1573F17EC21D49D438F9FAAC86D5D5CB34D4117F55C626AB6E55C4`.
The predecessor was built before the codec-identity commit and embeds `94114081`;
the unchanged predecessor kernel also exists at the `65a36ba1` source base.
The successor was built from that base plus the recorded kernel edit. Neither
informational version alone identifies the uncommitted source used by its build.

## Validation and limits

The first Full locked portable build passed with 921 warnings and zero errors.
The first affected test run passed 113 of 114 cases: exact PCM/history cases passed,
but an allocation bracket on the test-runner thread observed 7,160 additional
bytes in the stereo case. The standalone successor measured zero in all fourteen
rounds. The corrected regression isolates its unchanged measurement on a dedicated
thread without flowing the runner execution context; its assertion remains exactly
zero. The initial failure is retained, not discarded.

The Full locked Windows build passed with 311 warnings and zero errors. The final
test-only Full build passed with 614 warnings and zero errors against the unchanged
production references. All 114 affected XA/STR cases passed, including all four new
PCM/history/allocation cases. The combined run also passed 77 mobile checkpoint
cases (191 total, no skips). No changed-file diagnostics were reported; inherited
warnings and unavailable NuGet vulnerability-feed results remain unresolved.
This change does not establish native playback, new codec revisions, engine fidelity
or platform release readiness.

The kernel performs a fixed 224 samples per call: constant time and auxiliary space
for this format, approximately 1.4 KiB stack scratch, with caller-owned history and
output. Repeated group calls release that scratch on return. Growing an undersized
output list can still allocate; existing callers and the measurement reuse capacity.
Cancellation remains at the existing group boundaries. Encoded staging, replay
seeks and other retained buffering are separate work.

Bounded local evidence is under canonical Shared
`TestOutput/xa-kernel-allocation-20261013/`: predecessor/successor payload receipts,
source manifests, focused test reports and compressed build logs. The durable
program receipt is Shared's `docs/validation/nmt-xa-kernel-allocation-20261013.json`.
