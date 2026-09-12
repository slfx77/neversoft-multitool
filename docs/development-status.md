# Development status (unreleased)

This document follows development on `main`. It is not a support list for the
downloadable application. The published stable baseline when this tracker was
introduced on 2026-09-09 is **v1.3.4**; root `README.md` is reserved for release
documentation under the [release policy](release-policy.md).

Keep implementation progress and proposed README additions here or in the linked
documents. Their parser, CLI, corpus, and native-reference results do not by
themselves establish verification in the GUI. Some individual GUI checks may be
recorded there; a release review must select and verify the exact claims to ship.

## Work awaiting release review

| Area | Development references | Release documentation status |
|---|---|---|
| Shared Explore and glTF boundary | [Adoption and scoped verification](shared-explore-adoption.md) | Unreleased isolated snapshot; no new game-support claim |
| GBA Tony Hawk titles | [Support matrix](formats/gba-tony-hawk-support.md), [GAX audio](formats/gba-gax-audio.md), [rider animation](backlog/gba-rider-model-animation-handoff.md) | Pending review of each advertised GUI flow |
| GBC THPS1–3 | [GBC support](formats/gbc-support.md) | Pending review of each advertised GUI flow |
| J2ME, N-Gage, and Zodiac | [Mobile support](formats/mobile-support.md), [asset coverage and limits](formats/mobile-parity.md) | Pending review; distinguish dedicated CLI commands from GUI features |
| N64, DS, Wii, PSP, Xbox 360, and PS3 additions | [Corpus audit](corpus-robustness.md), [format references](formats/README.md) | Pending review by game, platform, and feature |
| Improvements to previously documented platforms | [Format references](formats/README.md), [corpus audit](corpus-robustness.md) | Promote only changes verified for the release candidate |

This is a review queue, not a claim that these areas lack implementation or that
every feature has the same validation status. Preserve detailed evidence and
remaining limits in the relevant reference document.

## Preparing a support claim

For each candidate addition, record the proposed user-facing wording, the game
and platform, whether it is GUI or CLI-only, the tested input/build and steps,
the observed preview/export result, and remaining limitations. Move accepted
claims into `docs/releases/<version>.md` during release preparation and update
root `README.md` only with that release. Unverified claims stay here or in their
format document and can be committed alongside ordinary development changes.
