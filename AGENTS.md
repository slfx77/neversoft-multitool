# Repository instructions

## README and releases

`README.md` describes the latest published stable release. It is not a report of
the current commit, corpus coverage, or work in progress.

- Follow [the release documentation policy](docs/release-policy.md) for support
  claims, staging, verification, and release pushes.
- Keep implementation progress, candidate README wording, and verification
  evidence in `docs/`. Start with [development status](docs/development-status.md).
- Do not promote parser support, CLI success, or automated test coverage into
  GUI support claims. Verify the specific game/platform/feature through the GUI
  before including new GUI support in release documentation.
- Stage explicit paths for ordinary commits. Exclude root `README.md`, even
  when it has local edits; inspect `git diff --cached -- README.md` before committing.
  Do not use blanket staging or `git commit -a` that would include it.
- Include root `README.md` only in a deliberate stable release commit, and push
  `main` with a new `vMAJOR.MINOR.PATCH` tag pointing to that exact tip in the same
  atomic push. Never create a tag or publish a release merely to pass the guard.
- Install the tracked push guard as described in the policy. Do not bypass it,
  hide README changes with index flags, or split the branch and release-tag pushes.

`CLAUDE.md` contains additional architecture, build, and development guidance.
Its implementation inventory describes development state, not released support.
