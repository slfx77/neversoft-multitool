# Foundation adoption and texture source lifetime

October 7, 2026. This checkpoint continues the six-milestone program and TB1–TB6.
Neversoft is the active consumer; AWE's common implementation handoff is retained,
with its deferred GUI, fidelity, quality and release requirements still open.

## Committed source

- Recovered foundation source and exact dependency adoption: `d938af3e`.
- Current texture lifetime runtime: `30490934c8dcd4e0d45832da039221ab17b08932`;
  preceding compatibility repair: `0e6270e10a02ca584beedc042d88bb196adb167a`.
- Recorded and working Shared pin: `00d66df3435dcf09575db0dabeffde7986f3942e`.
- Earlier existing-source checkpoints: corpus aliases `ca90206f`, GBC `62938715`,
  CHK rename command `44e53e51`, and VID frame-mode option `488055a0`.

The recovered set includes the 144 verified paths from the existing `c19f0923`
migration checkpoint. It was integrated into the canonical application rather
than replacing newer game readers or copying an entire historical checkout.
Four previously staged SampleGenerator deletions remain staged. Unrelated
corpus-test redesign, research, licenses and root README changes remain untouched.
No corpus rename command was executed.

## Implemented behavior

Textures now receives the window's source snapshot and borrows its archive backend
and original entry table. A thin adapter uses Shared `BrowserLease`,
`MediaInputOwner` and `MediaInputLease` to retain opened nested archives. Children
retire before their parents; the original source lease retires last.

Source replacement cancels and drains scan, count, preview and expansion work.
Queued updates check the initiating source. An admitted export captures its rows,
options and destination and retains its source independently. Replacement cannot
redirect that export. At most four workers run; individual failures leave successful
outputs intact. Cleanup failures retain the original handles for explicit retry,
and simultaneous operation/cleanup failures are reported together.

Window shutdown awaits texture retirement, including admitted exports. A scan
summary closes when its scan is canceled. New lifecycle status messages use the
existing live localization catalog.

The adoption also repairs the renamed Shared model type in the DDM adapter and
removes an old trim-analysis suppression from the Full profile. The DDM metadata
writer selects the nonreflective JSON overload. Existing geometry, material,
normal, native fallback and CLI behavior remain unchanged by these repairs.

## Verification boundary

| Check | Result |
| --- | --- |
| Full graph restore / committed-lock restore | Pass, including final current-source Full locked restore |
| Full portable test-project build | 928 warnings, zero errors; no diagnostics in the changed portable files |
| Full x64 Windows application build | 327 warnings, zero errors; no diagnostics in the changed Windows files |
| Focused portable tests | 101 pass, zero fail; one explicit DDM corpus case unrun |
| Interactive GUI | Queued until explicit desktop availability |

The focused tests cover seven new lifetime cases, retained nested WAD/PRE bytes,
source replacement with independent export cancellation, exact-entry guards,
incomplete scans and retryable cleanup. They also exercise DDM adaptation,
Explore ownership, archive streams, video conversion and VID/STR behavior. The
unchanged worldzone regression preserves its empty output directory and failure
exit code. These tests are narrower than the complete suite.

Full analysis exposes existing diagnostic debt. Earlier trim-policy/type errors,
introduced diagnostics and their repaired runs remain in the local logs; an
incremental clean build would not erase that debt. Unrelated dirty test redesign
is neither accepted nor validated by the selected run, so this is not a clean
recursive-checkout or release qualification.

Small logs and source/staging manifests are under
`../../Multitool.Shared/TestOutput/nmt-reconciliation-20261007/`:
`texture-portable-build-final.log`, `texture-focused-tests-final.log`,
`texture-windows-build.log`, `texture-windows-build-final.log`, and
`locked-restore-final.log`. The Windows build before the last GUI-only cleanup
repair reports 435 warnings; the final incremental build reports 327. The count
difference is not a claim of repository-wide warning removal.

## Next work

Audio is the next source-lifetime adoption: replace its second root archive open,
retain nested archives and N64 session context, and drain metadata, child reads,
preview and conversion before retirement. Reuse the existing Shared ownership
contracts and preserve the current source-replacement conversion-cancellation
policy, WAD language identity, decoder options and successful partial outputs.

Textures still needs real source-switching, pending-dialog shutdown and export
retirement interaction checks. Shared browser/image composition, executable
operation consolidation, codec/native fidelity, platform publishes, repository
quality and licensing remain separate unfinished work.

No desktop windows/input, WSL startup, backup generation, payload copy or public
publication was used for this checkpoint.
