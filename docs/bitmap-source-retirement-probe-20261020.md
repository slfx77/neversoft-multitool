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


R4 reference evaluation and retained application/dependency guards passed, but the actual probe-only Full build failed CS0103 at BitmapSourceRetirementChecks.cs(31,78): ExploreStrings was unresolved. No source binding or native run followed. The previous unsealed R4 preparation had not compiled this source; the real compiler exposed the omitted namespace. Existing R4 and R3 failure receipts remain unchanged.

The source-only repair adds using NeversoftMultitool.Core.Settings; after Microsoft.UI.Xaml.Controls and before Slfx77 imports, matching the existing Audio probe. Every other source byte is unchanged: all callable/body hashes, root localization ownership, 12 Bitmap assertions and 13 total observations remain exact. Raw source SHA-256 is 3dbb4ee9ce426d7c6714ae0c835ada01aca25e53d87b85a15c684fb2404bd1d6. The dated ledger addendum shifts current raw ranges by one line/40 bytes without re-reviewing unchanged bodies. This import repair is unbuilt/unexecuted; no acceptance is promoted.


## Actual R6 native result

The source-only and failed-attempt status above is historical. At NMT `2c5e1c941c92a1ace61341594e0f1c152ca3e94f` with exact Shared `15d3458e67a4feb407f10175684ff40049069606`, R6 seal `0e97ac794b07bb38cae3200186c79d978798e1ad4601a4fc307303ff55520fed` produced a probe-only Full build: **21 warnings / 0 errors / 28.25 s**, guards passed, **four inherited diagnostics / zero new owned diagnostics**. The retained R9 application at `caacf744dcae55925bceca82bfe34f846742b269` and dependencies were not rebuilt. Fresh passive binding accepted **seven unique source documents / eight occurrences**: current probe6 plus the unchanged Bitmap document in retained application producer/deployment.

Actual `--bitmap-reset` native execution passed **13/13 observations**. PID 61832 ran from `2026-10-20T15:44:42.7834406Z` to `2026-10-20T15:44:46.8380680Z`, exited normally with code 0, and was absent with its lease released. There was no timeout or forced termination, stderr was empty, and `cleanupFailures=[]`. This covers the existing controlled source-retirement lifecycle, native failure propagation, explicit cleanup retry/source retention and independent held input job.

Native `accepted=true`, `functionalAccepted=true` and `sourceIdentityAccepted=true` are limited to that contract. **`sourceQualityAccepted=false` and `overallQualificationAccepted=false` remain**: inherited Audio S3011 x2, main probe S3011 x1 and ProbeApplication S1075 x1 are still open, along with the existing retained application Bitmap IDE0011 at line 262. Zero new owned findings does not clear those warnings. Original R3 zero-observation failure, R4 compile failure and R5 source-quality failure remain immutable historical evidence.

The compact Shared result at `C:/dev/Multitool/Multitool.Shared/docs/validation/nmt-bitmap-retirement-native-20261020.json` records exact R6 receipt references/hashes, observations and raw flags. No image decode/export, full window shutdown, Texture/image mode10, corpus, general platform or release acceptance is claimed. This append does not modify or replay source guards, original receipts, source/M6 or pins.
