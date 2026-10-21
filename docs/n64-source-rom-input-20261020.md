# N64 original-source ROM input — October 20, 2026

Implemented and checkpointed at `4d9bea10b03b246868615e012f40fb35015237a4`, retaining exact Shared `e98f885cb9a4e659680d50d58382bb49a8f2eaca`. Qualification ran on the frozen working snapshot over `0d1cacca` before that ordinary checkpoint; the original build HEADs and receipts remain unchanged.

Nonphysical N64 audio preparation now opens the original asset through `AudioSourceInput` and fills one exact required ROM array in token-checked reads of at most 64 KiB. Seekable inputs use their remaining range; forward-only inputs use Shared's existing capped disk snapshot. Source/snapshot retirement finishes before the unchanged parser. The session remains lazy, caller-owned and cancellation-linked; physical-path/public array APIs and decoder/output behavior remain unchanged.

The runtime/carver still requires one complete ROM array. Forward-only preparation also uses 64 KiB copy scratch and temporary disk proportional to the ROM. Byte-only/compressed source implementations and downstream parser/carver/output allocations remain outside this bound. Read or retirement failures preserve their original exceptions and retryable cleanup markers.

Focused portable and Windows integration **pass**. The joined N64/SFX cohort ran **116 cases / 75 methods: 116 passed, zero failed or skipped, 2.516 seconds**, with normal exit and released ownership. N64 contributes **55 cases / 39 methods**, including **12 new cases / 9 methods**. Full runtime compilation is retained from unchanged source (313 warnings / 0 errors); corrected Full tests compile with 643 warnings / 0 errors; Windows Full `19041` compiles with 293 warnings / 0 errors. All three affected-source quality gates have zero actionable findings. Actual PE/PDB correspondence covers portable **27 documents / 41 occurrences** and Windows **15 / 30**. Inherited warning debt remains open.

The [component record](validation/n64-source-rom-input-20261020.json), [shared qualification record](validation/rom-and-cue-source-qualification-20261020.json) and [scoped callable review](complexity/n64-source-rom-input-20261020.json) retain exact hashes, counts and history. The original source-only state and rejected first test-build quality gate are distinct historical evidence.

These generated malformed-ROM tests establish input/ownership/allocation behavior, not new valid-game decoding fidelity. Whole-application/native GUI, listening, CLI, platform/published-binary and release acceptance remain open.
