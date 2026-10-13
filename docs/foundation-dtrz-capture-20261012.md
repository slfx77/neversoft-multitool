# Captured DTRZ browsing source

DTRZ listing now reuses its existing stream grammar through a borrowed range
cursor. The captured-primary filesystem uses that same original handle and extent
for metadata and both member read APIs. Replacing or deleting the naming entry
cannot redirect the opened archive to another file.

The independent final path-listing fallback is removed. Original metadata-only
admission, directory/member bounds, raw DEFLATE handling, eager decoded-size checks
and source-retirement rules remain. Borrowed listing preserves position and lifetime
on success and malformed/I/O failure. No parser or lifetime framework is added.

Full portable/test and Windows builds pass. 92 focused cases pass, including
five new captured/borrowed-source cases. No component diagnostic is introduced;
global diagnostic debt remains. The old extraction test changes only Build visibility;
every existing assertion and inherited JAMDAT corpus edit remains unchanged.
Shared remains pinned at `2f7d09ae71113daf61503137d9f6fb747c2c5b64`.
Canonical evidence: Shared `docs/validation/nmt-dtrz-capture-20261012.json`.

Native interaction, other processing buffers, rendering/animation fidelity,
quality/licensing, clean recursive/platform publishing and full M1-M6/TB1-TB6
acceptance remain open. This closes only DTRZ's browsing source identity gap.
