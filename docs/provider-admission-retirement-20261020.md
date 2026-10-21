# STR and VID1 failed-admission input retirement

Code checkpoint: `030ee67037c9b443a6de88ba80e471c385cbeff6`.
Exact Shared pin: `e98f885cb9a4e659680d50d58382bb49a8f2eaca`.

STR now preserves the original read, parse or cancellation error when cursor
cleanup also fails. It publishes the existing Shared partial-owner contract so
the cursor can retire before the prepared input on explicit retry. VID1 now
publishes its exact retained file or range owner when admission fails before a
decoder exists. Its existing decoder, audio, queue and source-lease ordering stay
in place. Codec math, timestamps, options, file flags and CLI contracts are unchanged.

Portable runtime Full passes with 313 warnings / 0 errors; corrected Tests Full
passes with 643 / 0. Neither has findings in the changed code. All **40 cases /
26 methods pass**, with no failures or skips, normal process exit and released
lease. This includes 13 new cases / 7 methods. Actual PE/PDB correspondence binds
seven source documents in nine producer, deployment and test occurrences.

The first run passed 35 cases and failed five new STR cases because their fixture
paths were relative. The constructor rejected them before provider admission.
Only three fixture path expressions and their M6 bindings were repaired. The
qualified runtime was retained; the original failed report remains separate.

[Exact receipts and source hashes](validation/provider-admission-retirement-20261020.json)
identify the frozen working snapshot at parent `8e0e42e9`. Qualified source and M6
bytes are unchanged in the code checkpoint; embedded binary revision metadata was
not rebuilt at that checkpoint. The inherited four staged deletions and README
remain untouched.

The Windows rebuild is deferred to the next consolidated NMT GUI batch.
Native playback, listening, real-title codec fidelity, Linux/applicable macOS,
published binaries and release acceptance remain open. The optional real-title
Atvi corpus test was excluded.

Advance the [common-workflow handoff](foundation-common-workflow-handoff-20261008.md#route-disposition)
toward Bethesda ownership coordination. Do not start another generic NMT/video
framework pass without a concrete missing implementation. NMT still retains
format-specific buffering, archive reopening and localization implementation work,
alongside its separate acceptance queue.
