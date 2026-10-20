# Texture source retirement

This source candidate at NMT 485f53895e9a319987f3e4629f5410661ad0fdd9 retains
exact Shared 15d3458e67a4feb407f10175684ff40049069606. It is
**unbuilt / unexecuted**; existing Audio or map qualifications do not qualify
this Texture change.

Shared RetainedAsyncDisposal now owns failed root cleanup bookkeeping. A raw
pending queue retains roots across early callbacks until the existing scan,
count, preview, expansion and thumbnail readers drain. Remaining roots transfer
to captured handles before retry callbacks. Older failed owners receive one
explicit retry, then fresh handles receive their first attempt. New failures
wait for a later reset.

Reset publishes its task before native/user callbacks, deliberately repairing
synchronous reentry. Overlapping calls join complete retirement. Captured cleanup
and cancellation retain the existing aggregate; genuinely escaping cancellation
keeps canceled task status/token without promising original awaited OCE identity.

Texture's scanner already retains marked inputs inside ExploreSourceLifetime,
before cancellation/status normalization. That path, both source loaders, real
leases, child-before-source cleanup, export retry order and preview ownership are
unchanged. Audio's separate scan-root transfer and temp-directory behavior were
not copied into this tab.

Windows compilation/source binding and actual Texture native held-reader,
failed-root retry, reentry, marked scan and source replacement checks remain
open. No new tests or framework were added, and no GUI, codec, performance,
platform or release acceptance is claimed. The scoped record is
docs/complexity/texture-source-retirement-20261019.json.


## Qualification — October 20, 2026

Committed source935/exact15d now passes the scoped112-case test successor and
Windows293/0 build with actual source binding. The four changed Windows drivers
report no warnings. The probe build failed WMC1006; native Audio9 did not run,
and other native lifecycle gates remain open. Earlier unbuilt and historical
results above retain their original source scope.
[Exact results and limits](../../Multitool.Shared/docs/foundation-source-qualification-20261020.md).
