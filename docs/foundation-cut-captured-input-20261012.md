# CUT captured-input extraction

The physical extractor now captures a CUT once, parses its directory once and
uses those same bytes for names, exported members and the CIF manifest. It no
longer reopens the path for entry construction or allocates a member-sized array
for each output. Existing Shared borrowed-memory and output ownership helpers
publish each member with a 64 KiB copy buffer.

Names, platform suffixes, duplicate disambiguation, manifest fields, path
preflight, completed callbacks, overwrite and cancellation boundaries remain.
An admitted member finishes before the next cancellation boundary; cancellation
from the final callback still permits the manifest. Member publication now stages
the output before replacement, preserving existing destinations on writer failure.

Full Release portable311/0, test613/0 and Windows308/0 builds pass. The final
affected cohort has 33 passes, including seven new behavior/allocation checks;
three explicit corpus sweeps are not run. An actual portable CLI extraction
checks exact member bytes and manifest fields. Two unchanged JSON trimming
warnings remain; no new changed-code findings or global diagnostic clearance.

One complete source array, independently buffered listing and format-specific
QB/CIF metadata parsing remain streaming gaps. Native interaction, wider corpus,
remaining common workflows, advanced fidelity and final quality/licensing/
platform/release acceptance remain open. Shared stays at exact `82f2fa0a`.
The canonical receipt records source, payloads and the original test-fixture and
harness failures; production source was unchanged through their corrections.
