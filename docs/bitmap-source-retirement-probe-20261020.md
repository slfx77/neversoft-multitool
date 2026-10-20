# Bitmap native probe — localization setup repair

Source-only repair; **UNBUILT / UNEXECUTED**. The original R3 failure is preserved: normal exit 1, zero observations, PID 20672 absent, coordinator lease released, no forced termination and no wrapper cleanup failures. Actual load/reset and tab cleanup reached `LiveText.Owner` line 60 without the root localization context. R3 is not accepted.

The Bitmap mode now creates the existing `LocalizationController(new DisplayLanguage(ExploreStrings.Create))` and attaches it to the probe root before constructing/loading the actual tab, matching the existing Texture mode's setup. The controller remains attached and alive while the tab drains or fails retirement; a later explicit cleanup retries the actual tab. Only successful tab retirement permits context detachment and controller disposal. Other modes have no Bitmap controller, so their root context is untouched.

Both bounded held-job waits now explicitly pass `CancellationToken.None`. The browsing snapshot is deliberately canceled while the independent input job must still read its retained source; forwarding that canceled token would change the assertions' behavior. This is a narrow response to the two existing S8949 findings, not a claim of analyzer clearance.

All 12 Bitmap `Check` invocations are byte-identical, and the unchanged common `fixture-unchanged` observation keeps the original total of 13. The early native-fault method and load/reset wrappers are byte-identical. Production `LiveText`, `BitmapConverterTab`, the common three probe files, Audio/Video/Texture modes and exact Shared pin are unchanged. No screenshot infrastructure or new observation is added.

Current source SHA-256: `e1990b2448e45582543b836aa0f0b3857233b4a7e6d5f5ccc33a207fd36facf7`.

| Changed callable | Raw line range | Raw callable SHA-256 |
| --- | --- | --- |
| `CheckBitmapSourceRetirementAsync` | 29–74 | `01f659eacb135b40dfc4fcee9b4464fe44dd97c41d1b2cfeaca9b858d412250e` |
| `CheckBitmapActiveJobAsync` | 111–144 | `b2860dab0baa2eedef216e7f43a7e5dbd781f72d86d2375b02bd2f6d570bf047` |
| `CleanupBitmapAsync` | 160–204 | `7fec385db19cf72202b11ebe61a1342b87bbf3d3f1744b0ec4256b1ca27ffe6b` |
| `CheckBitmapActiveJobAsync.heldAction` | 123–128 | `66931217b9a2e0f1a67eb4946faa27e14229c5c96e2e416457e23859845902ef` |

The [dated ledger addendum](complexity/bitmap-source-retirement-probe-20261019.json) retains the original review and records exact byte ranges/body hashes and immutable R3 evidence hashes. Added bookkeeping is O(1); existing localization construction/bindings, native controls, reflection, IO and asynchronous job/tab draining remain external costs. No payload buffer or source copy is added.

The source parser accepts the changed code with zero errors after replacing the pre-existing empty collection expression with a grammar-compatible equivalent in memory only; that original expression remains unchanged in the file. No SDK, analyzer, test or native workload ran for this repair. Existing diagnostics, native fault propagation, GUI fidelity and release acceptance remain open.
