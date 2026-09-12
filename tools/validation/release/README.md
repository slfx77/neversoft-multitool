# Release policy validation

`test_readme_push_guard.py` verifies `.githooks/pre-push` using temporary working
repositories and bare local remotes. It requires Python 3 and Git; Git for
Windows supplies the shell used by the hook. No Python packages are needed.

From the repository root:

```sh
python tools/validation/release/test_readme_push_guard.py
```

The suite makes real pushes covering development commits, root versus nested
README changes, ancestor and reverted changes, merge history, initial main
publication, release tag types and targets, existing tags, and missing remote
baselines, plus forced rewinds. It repeats these checks with SHA-256 object IDs
when supported. Temporary repositories under `TestOutput/release-guard/` are
removed automatically; the suite does not change
the working repository, its configuration, or any network remote.

See [the release policy](../../../docs/release-policy.md) for hook installation
and the release publication process.
