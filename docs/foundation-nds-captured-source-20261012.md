# NDS retained browsing source

NDS metadata and member reads now use one owned file handle. Previously the
factory closed the listing input and reopened its pathname for members, allowing
a replacement to combine two file generations. The existing disk filesystem
now accepts the captured handle and extent through `OpenWithListing`.

The factory borrows Shared's range stream for listing, then transfers the same
handle into the filesystem. Ordinary malformed-input rejection is preserved.
Failed cleanup retains existing Shared retirement owners; marked failures remain
reachable instead of becoming an ordinary null result. Companion construction,
other archive routes, CLI contracts and Shared's exact `d16f3e87` pin are unchanged.
Browsing adds no disk snapshot or complete ROM array.

The affected cohort passed 40 cases, including eight new cases. Three original
Sk8land/DHJ/PG cartridge checks passed separately. These cover pathname replacement
and deletion, both member APIs, bounded allocation, borrowed cursor ownership,
ordinary cleanup, retry ordering and marked factory failure propagation.

The initial portable build found S4136 overload placement; the helper was moved
below the adjacent overloads. The successor full test build also rebuilt the
portable application and references, passing with no changed-file findings.
The Windows result is recorded in the canonical Shared validation receipt.

This is a source-integrity increment, not completion of the NMT migration or the
six-milestone program. GUI replacement interaction, wider adapters, fidelity,
quality, licensing and platform/release checks remain open. Original staging,
README, dependency locks and peer coordination are preserved.
