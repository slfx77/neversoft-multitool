# PSS decoder retirement - 20 October 2026

The PSS wrapper now delegates its one owned decoder to the existing Shared `MediaInputOwner`. Previously its private retirement task could call the child before publishing that task, so a child close callback re-entering parent disposal could close the child twice. Admission now closes and the retained first frame clears before delegation; the Shared owner publishes/coalesces the active attempt and permits an explicit retry after failed or canceled cleanup. A successful close is not repeated. First-frame copying, timestamps, codec selection and seek rules are unchanged.

The candidate is source-bound over NMT base `e3a6901fe1e2bbdfd7e0dd52ee04443708afb786`, with exact Shared pin `e98f885cb9a4e659680d50d58382bb49a8f2eaca`. The [qualification record](validation/pss-decoder-retirement-20261020.json) records full source and evidence hashes; the [scoped callable review](complexity/pss-decoder-retirement-20261020.json) covers only the constructor, disposal and new tests/Task bridge.

Portable qualification is accepted:

- Original Release/Full runtime build: 313 warnings, zero errors and zero affected diagnostics; retained without rebuilding after test-only repairs.
- R3 Release/Full test build: 643 warnings, zero errors and zero affected diagnostics.
- Exact focused cohort: **19 cases / 12 methods passed**, zero failures/skips, 0.477 seconds. Three new cases cover reentrant task publication, exact failure/cancellation identity, closed admission and explicit retry without repeating success. Existing provider cases remain included.
- Actual producer/deployment binding: five unique source documents, seven occurrences. Test process exited zero, was absent afterward, released its lease and did not time out.

The original and R2 test builds both compiled successfully (645 warnings / zero errors) but were rejected by two scoped S5034 findings. Those attempts remain preserved. The successor directly awaits read ValueTasks in assertion callbacks and consumes each fresh disposal ValueTask once through a Task bridge; no suppressions or removed assertions were used. Existing warning debt remains.

**Focused component qualification is accepted.** The terminal Windows Release/Full build (`net10.0-windows10.0.19041.0`) exited zero with 293 warnings, zero errors and zero actionable/affected diagnostics. Its actual producer/deployment binding matched two unique source documents in four occurrences. The qualification record includes both terminal receipt and binding hashes; Windows is no longer pending.

These results establish synthetic consumer lifetime behavior and focused provider regressions. They do not establish actual PSS playback, codec fidelity, audible correctness, corpus coverage, GUI acceptance, whole-application acceptance or release readiness.
