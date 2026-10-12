# NMT NDS streaming checkpoint

October 12, 2026. Exact Shared `4c75810f` is unchanged; source follows NMT `2918d0c1`.
The receipt records the application checkpoint; full NMT migration remains open.

NDS listing and extraction now use bounded full-ROM admission and one metadata
grammar over borrowed bytes or a seekable stream. The existing byte API remains
borrowed. Nitro directories, names, FAT entries, overlays, header CRC/detection,
permissive malformed-data behavior and existing limits retain their original rules.
Parsed directory tables and output descriptors remain proportional to metadata.

The owning archive snapshot helper is reused by CUT and NDS. Actual Archive
Extractor and CLI operations retain the admitted source through their jobs, close
the original before publishing outputs, and protect original bytes across source
replacement and output aliases. Shared supplies bounded ranges, snapshots,
publication and ordered retirement; no new Shared framework or pin is introduced.
Portable borrowed-stream callers must keep the source immutable during use.

Member paths/order, loader components, verbose counters, cancellation boundaries,
partial success and overwrite behavior are preserved. Narrow S112/CA2201 pragmas
retain the byte API's original malformed-input IndexOutOfRangeException; the
negative-FNT regression passes. Public listing and borrowed extraction avoid
complete encoded ROM and member arrays; operation snapshots use bounded disk I/O.

Scope: NDS reader/cursor; archive snapshot-helper rename; CUT/retained-input adapter;
existing Archive CLI/GUI dispatch; NDS streaming fixture and ownership tests.
Full portable, test and Windows builds pass. Portable has 311 warnings; Windows
has 308. Both have zero errors and no introduced scoped findings. The ordinary
cohort passes 81 cases, including 20 new cases; Sk8land/DHJ/PG cart checks pass
3/3 without skips, giving 84 unique passes. Of six initially unselected explicit
cases, the three NDS carts are qualified; three CUT sweeps remain unrun. Actual CLI
preserves six exact files and banners/counters, with exit codes 0 and 1 for valid
and malformed inputs; disposable fixtures are removed.

Initial missing-import failure and passing successors remain in the local evidence.
Disposable CLI inputs/outputs are removed; original staging, README, all 46 locks
and raw peer bytes remain protected. Native source replacement, cancellation,
shutdown and picker/layout interaction; explicit corpus fixtures; remaining
workflow/fidelity, quality/licensing, platform publish and release gates stay open.
All M1-M6 and TB1-TB6 remain active. No GUI, WSL, public push or release is claimed.
