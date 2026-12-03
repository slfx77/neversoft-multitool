# Release documentation policy

Root `README.md` is the landing page for the **latest published stable release**.
Development on `main` must not turn it into a list of everything implemented in
the current commit. This policy applies to maintainers and coding assistants.

## Where updates belong

| Information | Location | When to commit |
|---|---|---|
| Released features, requirements, usage, and limitations | Root `README.md` | Deliberate stable release only |
| New game/platform support, implementation progress, candidate README text | `docs/development-status.md` and relevant `docs/formats/` or backlog documents | With the development change |
| Verification scope and results for a release candidate | `docs/releases/<version>.md` | During release preparation |
| Architecture, tooling, and contributor instructions | `AGENTS.md`, `CLAUDE.md`, `docs/`, and tool READMEs | With the relevant change |

The restriction applies to the root README, including wording corrections.
READMEs below `docs/` and `tools/` are ordinary development documentation.
Keep drafts in tracked development docs rather than maintaining a permanently
dirty root README. If the root README is edited during release preparation, its
unstaged changes must be left out of unrelated commits.

## What qualifies as supported

New support claims must identify the game, platform, feature, and available
interface. A parser, a CLI export, a corpus census, a golden-file comparison, or
shared GUI/CLI decoder code does not establish that the GUI works.

Before advertising a feature in the GUI, exercise it in a Windows release
candidate build using representative real assets: discover/open the input in the
relevant tab, inspect the preview or playback where applicable, export through
the GUI, and inspect the result. Exercise folder, archive, batch, animation, and
seek routes when the proposed wording promises those routes. Record the actual
game build, asset paths, application commit/build, steps, results, tester/date,
and known limits in the release verification record.

CLI-only features may be documented explicitly as CLI-only after verifying their
released command and output. They must not imply GUI availability or qualify an
entire game as tested. Keep unverified, partial, and experimental additions in
development docs until their advertised scope is ready. Avoid blanket claims
such as "all titles" or "fully supported" based on a few files or related formats.

Existing release documentation is a historical baseline, not retrospective proof
of GUI testing. Narrow doubtful wording; do not invent verification records.
Release records must retain a readable summary in Git: ignored `TestOutput/`
captures can supplement it but cannot be the only evidence a reviewer can see.

## Ordinary development commits

Stage named files and inspect the index before committing:

```powershell
git add -- src/path/to/changed-file.cs docs/formats/relevant-format.md
git diff --cached --stat
git diff --cached -- README.md
```

The last command must show no root README changes for an ordinary commit. If it
was accidentally staged, `git restore --staged -- README.md` removes it from the
index while keeping the working copy. Do not use `git add .`, `git add -A`, or
`git commit -a` when they would include a pending README edit. Do not use
`assume-unchanged`, `skip-worktree`, or `.gitignore` to conceal a tracked README.
Before a normal push, also review `git log origin/main..HEAD -- README.md` after
refreshing the remote tracking branch: an earlier outgoing commit counts too.

## Stable release procedure

Install the .NET SDK specified in `global.json`. The test and release workflows
use that SDK with a locked restore. When changing the SDK, verify the package
locks and included runtime notices match the new runtime before release.

1. Choose the next stable `vMAJOR.MINOR.PATCH` version and update `<Version>` in
   `src/NeversoftMultitool/NeversoftMultitool.csproj` to the matching numeric
   version before building the candidate. Check that the application reports it.
   Create `docs/releases/<version>.md` with the intended README claims and the
   verification record described above. Run the applicable build/test checks and
   GUI checks on the code that will ship. Recheck affected flows if that code changes.
2. Review root `README.md` against the previous stable release and the candidate
   verification record. Promote only verified scope, retain limitations, and
   update the displayed release version, download link, requirements, and examples.
3. Stage the reviewed release files explicitly, including root `README.md` when
   changed. Inspect `git diff --cached` and commit the release preparation on
   `main`. Confirm the final release commit contains the intended code and docs.
4. Create a **new** stable tag at that exact `main` tip, then send the branch and
   that tag together. For example, after substituting the actual version:

   ```powershell
   git tag -a vX.Y.Z -m "Release vX.Y.Z"
   git push --atomic origin main refs/tags/vX.Y.Z
   ```

   Do not push the README commit to `main` first and add the tag later. Do not
   reuse or move an existing release tag. An annotated or lightweight tag is
   accepted by the guard; the example uses an annotated tag.
5. Confirm that [Build and Release](../.github/workflows/build.yml) created a
   draft with the three binary archives, both matching source archives and
   their source receipt. Assemble and verify the native image relink delivery
   described in the distribution notice before publishing the draft. Confirm
   the published downloads after release. A source fix requires a fresh
   version and tag.

The workflow builds on `main` pushes and pull requests. It prepares release
drafts **only for `v*` tag pushes**. Editing the README does not trigger
publication on its own. Do not manufacture a release to get a documentation edit
past the guard. Prereleases do not replace the stable README: keep their new
claims on a candidate branch, in development docs, and in prerelease notes.

Each candidate includes `BUILD-RECEIPT.json` beside the executable. It records
the NMT commit, recursive submodule pins, .NET SDK, restore and publish arguments,
and executable digest. Compare the three source revisions with the tagged tree
and use the digest to check the extracted executable. The `-o .` argument in
the receipt refers to the recipient's chosen output folder. Use the receipt
with the matching source and relink materials described in the
[rebuild guide](framework-build-candidate.md) and
[distribution notice](../DISTRIBUTION-NOTICE.md).

Prepare the matching local source bundle with Python 3.11 or later:

```powershell
python tools/validation/release/archive-candidate-source.py TestOutput/release-source --commit vX.Y.Z
```

Extract both tarballs into the same directory. `SOURCE-REVISIONS.json`
identifies the application commit, the Shared pin, and both archive digests.
Rebuild from the extracted tree with the restore and publish arguments in
`BUILD-RECEIPT.json`. The bundle includes Shared's compile inputs and local
Win2D feed. NMT's retail test fixtures, Shared's internal validation media,
and the two optional VU research scripts with PCSX2-derived decode tables
stay in the development checkouts. Matching native image relink materials
come from the separate delivery described in the distribution notice.

After binding the native image materials, verify the unpacked delivery and
the source bundle together:

```powershell
python tools/validation/release/check-candidate-delivery.py $deliveryRoot TestOutput/release-source
```

This checks all three build receipts against the archived commits and SDK.
It compares the delivered application license and notices with the archived
source, including the source-method notices and the Windows GUI distribution
notice. Only Windows-style line endings are normalized. It also verifies
each executable identity against the local relink binding.

The atomic push couples the branch and tag updates. GitHub Actions prepares
the draft asynchronously, so the README can describe the incoming release
while delivery verification is in progress.

## Local push guard

The tracked [pre-push hook](../.githooks/pre-push) rejects an outgoing update to
`refs/heads/main` when any outgoing commit changes root `README.md`, unless the
same push creates a stable `vMAJOR.MINOR.PATCH` tag resolving to the exact new
`main` tip. A README change in an earlier commit, even if later reverted, counts.
Changing the README by rewinding `main` also requires a matching new release tag.
An unrelated tag, prerelease tag, or previously published tag does not qualify.
Ordinary development pushes, non-main branches, and tag-only releases remain
available; the README staging and verification rules still apply.

Enable it once per checkout, from the repository root:

```powershell
git config --local core.hooksPath .githooks
```

Check `git config --show-origin --get core.hooksPath` and the current hook directory
first. Preserve or integrate existing active hooks before changing their path.
On Unix, also run `chmod +x .githooks/pre-push` if the checkout lacks execute permission.
When first committing the hook, use `git add --chmod=+x -- .githooks/pre-push`
to retain that permission in Git, including when staging from Windows.
Hook scripts use LF endings and Git's shell; Git for Windows supplies that shell.

The hook is local and must be enabled in each clone. It cannot check GUI quality,
guarantee a workflow succeeds, enforce atomic push options, or prevent GitHub web
edits and server-side merges. Apply the same release procedure there: release
preparation branches must be brought into local `main` and pushed with their tag,
not merged through the web UI ahead of the release. Do not use `--no-verify` to
bypass the guard. A post-push CI failure would occur after GitHub displays the
README, so it is not a substitute for this staging/push policy.

Run the isolated local Git integration checks with:

```powershell
python tools/validation/release/test_readme_push_guard.py
```

## Initial correction

This policy was introduced on 2026-09-09 with `v1.3.4` (published 2026-07-26) as
the stable baseline. The corrected root README removes later development claims
and qualifies the historical coverage wording. That working-copy correction is
still subject to selective staging: it accompanies the next deliberate stable
release, with its version and scope reviewed then. Installing this policy does
not authorize or publish that release.

At introduction, remote `main` was `3c9028e0` and local `main` was 42 commits ahead,
including README-changing commit `ca8cffb3`. The guard therefore already rejects
an ordinary push of that unpublished history. Before the next push, those README
edits must be separated from the unpublished development history in a deliberate
history cleanup, or that history must wait for an intended stable release.
Unstaging the working-copy draft or adding a later revert does not remove an
earlier outgoing README commit. Installing this policy leaves that history intact.
