# N64 batch operation - 20 October 2026

The qualified component routes whole-catalog N64 reference export through the existing Shared sequential and recoverable operations. It retains catalog order, unavailable rows, original cancellation timing and the same six recoverable families: `InvalidDataException`, `IOException`, `UnauthorizedAccessException`, `NotSupportedException`, `ArgumentException` and `OverflowException`. Cancellation and other failures still stop the batch; original recoverable exception objects remain available for reporting.

Complete output-alias preflight and protected-source capture remain before publication. The pending `inProgress` catalog replaces an earlier completion claim before WAV updates. Each WAV uses the same transaction; earlier completed WAVs survive a later failure/cancellation, while an interrupted batch does not publish a completed catalog. The session, catalog, ROM, source leases and transactions remain caller-owned; prepared data is consumed synchronously inside the existing session callback.

Qualified source is committed as `7e4ca6a3a328028eb35a55b217364dffba6f1b06`, consuming exact Shared `e98f885cb9a4e659680d50d58382bb49a8f2eaca`. R2 receipts retain baseline `4f2eda40028088a198238ca45f3ad2f1dd51f581` because execution preceded the checkpoint; qualified source raw hashes are unchanged. The [qualification record](validation/n64-batch-operation-20261020.json) records final source/M6 hashes and actual receipt links. The [scoped callable review](complexity/n64-batch-operation-20261020.json) does not close the whole-program audit.

**Actual R2 scoped component qualification is accepted:**

- Release/Full portable runtime: 313 warnings, zero errors/affected diagnostics; test build: 643 warnings, zero errors/affected diagnostics.
- Exact **34 cases / 14 methods passed**, zero failures/skips, 1.261 seconds. Four additions contribute 13 cases; the original 21 cases / 10 methods and independent WAV/report/source-protection assertions remain.
- Portable correspondence: seven documents / 13 occurrences. Windows Full: 293 warnings, zero errors/affected diagnostics, with six documents / 12 occurrences bound.
- Test process81632 exited zero, was absent afterward, released its lease and did not time out. All scheduled component jobs are terminal.

R1 compiled with314warnings/zeroerrors but failed scoped quality on S1125 at `N64AudioOutput.cs138`. That rejected runtime receipt remains intact; R1 tests and Windows did not run. R2 repairs the Boolean literal without suppression. Existing warning debt remains.

Shared adds O(row count) plan/result metadata. This slice does not remove whole-ROM buffering or change decoder math, loops or fidelity. Native playback, listening, standalone public CLI process, real-game/corpus, GUI, whole-application, platform and release gates remain open.
