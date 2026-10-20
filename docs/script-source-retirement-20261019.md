# Script source retirement

This source candidate at NMT 0a52eaa47dcf82eb4216fd9db901b81d3ad89e94 retains
exact Shared 15d3458e67a4feb407f10175684ff40049069606. It is
**unbuilt / unexecuted**. Other components' qualifications do not qualify Scripts.

Shared RetainedAsyncDisposal now retains failed root cleanup. Original roots
remain in a raw pending queue across early callback failures and until the
existing scan/details/content readers drain. The unchanged contents-cleared and
file/node projection-empty barriers gate both older failed retries and first
attempts. Every fresh handle registers before retry callbacks; new failures wait
for a later explicit reset.

Reset publishes its task before native/user callbacks, deliberately fixing
synchronous reentry. Overlaps join full retirement. Captured cleanup/cancellation
keeps the existing aggregate; genuinely escaping cancellation preserves canceled
task status/token without promising original awaited OCE identity.

Content/fallback owners still retire before roots. The source loader, scanner,
normalization, filters, selection, parser and preview ownership remain unchanged.
Independent exports still acquire their existing source lease; source reset
neither cancels nor waits for those jobs. No extra owner, framework, worker or
automatic retry was added.

Windows compilation/source binding and actual Scripts content/projection failure,
held-reader/export lease, explicit-retry and reentry checks remain open. Native
source replacement, full-tab shutdown, fidelity, performance, platform and release
acceptance are not claimed. The scoped record is
docs/complexity/script-source-retirement-20261019.json.


## Qualification — October 20, 2026

Committed source935/exact15d now passes the scoped112-case test successor and
Windows293/0 build with actual source binding. The four changed Windows drivers
report no warnings. The probe build failed WMC1006; native Audio9 did not run,
and other native lifecycle gates remain open. Earlier unbuilt and historical
results above retain their original source scope.
[Exact results and limits](../../Multitool.Shared/docs/foundation-source-qualification-20261020.md).
