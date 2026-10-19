# Prepared KVAG conversion — October 19, 2026

Source checkpoint only. No build, tests, decoder, GUI or allocation benchmark has
run for this change. The Shared pin remains `9dc5490d`.

The prepared-byte WAV entry point now borrows its existing encoded array through
a read-only cursor and calls the same bounded converter used by original sources.
This removes its complete decoded PCM allocation (four bytes per encoded byte)
and duplicate staging/move/delete implementation. The existing converter keeps
16 KiB encoded windows and independent channel predictors; Shared owns output
publication. The input array itself remains allocated by its caller.

The public `Decode` API, sample-rate override, authored-rate default, output
names/counts and invalid-input diagnostic remain. Failed transactional cleanup
now propagates the existing retry owner rather than being hidden by manual stage
cleanup; this is an explicit ownership repair.

Seven additive cases cover mono/stereo samples across window boundaries, rate
defaults/overrides, original bytes, malformed input, destination conflicts and
the null-input compatibility diagnostic. Existing test bodies remain unchanged.
The cases are unexecuted. Current portable/Windows builds, affected CLI/source
regressions and allocation evidence remain open.

[Scoped callable review](complexity/kvag-prepared-bounded-conversion-20261019.json).
