# Mobile test portability checkpoint

This checkpoint preserves the inherited per-package references and corpus-layout
adaptation for Project 8 body, pose and scene tests and the Project 8/Proving Ground
image-bank tests. It does not add parser or GUI capabilities.

The five reference JSON files were already present in the working tree. They are
retained unchanged. Tests now require the complete expected output-key set for
each explicitly selected package, including all generated slope images. A separate
package reference distinguishes a known package with no slopes from an unknown
package. Missing outputs, unexpected outputs, changed hashes, duplicate JSON keys
and duplicate selected identities fail comparison. Tests never write references;
the old `NEVERSOFT_RECORD_PACKAGE_GOLDENS` record-and-pass branch was removed.

## Coverage boundary

The current catalog supplies 52 Project 8 and 63 Proving Ground packages. Its
references contain 52 body/pose/scene entries, 115 image-bank entries and 30
generated slopes. The historical aggregate assertions covered 88 Project 8,
164 combined packages and 51 slopes. These are different populations; passing
the current tests does not prove equivalent historical coverage.

The inherited [corpus scope document](formats/mobile-corpus-scope.md) records the
move to CorpusTool and exclusion of redistributor relabels, re-zips and mods.
Historical aggregate values remain available in Git. The per-package reference
values have no independently recovered derivation from those aggregates in this
checkpoint; they are retained regression baselines, not new engine-fidelity
evidence. No expected hashes were generated or revised during this work.

Packages selected by the current catalog must have references and readable inputs.
Packages absent from that catalog are outside this run. Optional-corpus skips
remain explicit when the catalog itself is unavailable. The complete original
format census still requires its corresponding inputs and oracle evidence.

## Validation

Four existing test classes exercise the current package layout, and fourteen new
helper cases cover completeness, zero-output packages and malformed references.
All 77 cases passed without skips. The combined run passed all 191 cases including
the affected XA/STR group. The test-only Full build passed with 614 warnings and
zero errors, with no changed-file findings. The exact test result is recorded in canonical
Shared's `docs/validation/nmt-xa-kernel-allocation-20261013.json`; this shares one
compilation with the XA allocation regression while leaving production references
unchanged. Whole-repository diagnostics, native interaction and platform release
validation remain separate obligations.
