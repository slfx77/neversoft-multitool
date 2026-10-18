# Archived DSP source probing

October 18, 2026. Source, portable tests and Windows consumer integration are
qualified; interactive archive browsing and wider acceptance remain open.

Extensionless audio discovery inside an archive uses the existing complete DSP
stream validator through `WiiDspAudio.ProbeSource`. One owned readable cursor
validates the header, every frame and exact EOF in fixed-size blocks. Forward-only
input needs no encoded snapshot or decoded PCM. A source implementing only the
legacy `ReadBytes` compatibility API can still buffer internally.

The scan retains a typed DSP result. Row construction reuses its format and
duration, avoiding additional complete payload reads. This assumes the archive
occurrence remains immutable during its retained source-generation snapshot.
Conversion validates its own input; source replacement and lease owners remain
in place. An FSB3 first word declines this shortcut and retains existing format
priority. Non-DSP, loose raw-SPU and physical-file policies remain intact.

Cancellation and marked cursor-retirement failures reach the existing scan owner
instead of disappearing in the unreadable-candidate catch. Ordinary unreadable
entries keep their previous discovery behavior. Failed retirement remains
retryable before the source lease can close.

All 92 affected portable cases pass, including 27 new cases, with no skips.
Full Release portable/tests and Windows builds report 625 and 293 warnings,
respectively, zero errors and no changed-file diagnostics. Twenty-five actual
source/PDB occurrences and test deployment match. Six windowless checks of the
built Windows scanner and row code pass, including original cursor use, metadata
reuse, FSB3 priority, raw fallback, cancellation and failed-close ownership.

The initial run passed 91 of 92 cases: one new failure fixture had an empty range
and never reached its configured read fault. Giving that fixture one byte fixed
the setup; runtime code, exception-identity assertions and budgets did not change.
The original failed result and source are retained.

No GUI, audio playback or real-archive corpus was exercised by this batch.
Interactive replacement/publication, platforms and release readiness require
separate evidence. This is development status, not a stable-release support claim.
