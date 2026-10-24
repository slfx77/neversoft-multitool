"""Exercise the README release guard through real pushes to temporary Git remotes.

Run from any directory: python tools/validation/release/test_readme_push_guard.py
Requires only Python 3 and Git (including Git's shell on Windows).
"""

import os
from pathlib import Path
import stat
import subprocess
import tempfile
import unittest


REPO_ROOT = Path(__file__).resolve().parents[3]
GUARD = REPO_ROOT / ".githooks" / "pre-push"


class ReadmePushGuardTests(unittest.TestCase):
    object_format = "sha1"

    def setUp(self):
        output = REPO_ROOT / "TestOutput" / "release-guard"
        output.mkdir(parents=True, exist_ok=True)
        self.temp = tempfile.TemporaryDirectory(prefix="case-", dir=output)
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.repo = self.root / "working"
        self.remote = self.root / "remote.git"
        self.env = os.environ.copy()
        # Keep the user's Git configuration and repository out of these checks.
        for name in list(self.env):
            if name.startswith("GIT_"):
                del self.env[name]
        self.env.update(
            GIT_CONFIG_NOSYSTEM="1",
            GIT_CONFIG_GLOBAL=os.devnull,
            GIT_TERMINAL_PROMPT="0",
            LC_ALL="C",
        )
        for path, bare in ((self.remote, True), (self.repo, False)):
            args = ["init", "--initial-branch=main", f"--object-format={self.object_format}"]
            if bare:
                args.append("--bare")
            result = self.run_git(*args, str(path), cwd=self.root, check=False)
            if result.returncode and self.object_format == "sha256":
                self.skipTest("This Git installation does not support SHA-256 repositories")
            self.assertEqual(result.returncode, 0, result.stderr)
        self.run_git("config", "user.name", "Release Guard Test")
        self.run_git("config", "user.email", "release-guard@example.invalid")
        self.run_git("config", "core.autocrlf", "false")
        self.run_git("remote", "add", "origin", str(self.remote))
        self.commit("README.md", "Published release\n")
        # Establish the previously published README before enabling the guard.
        self.run_git("push", "origin", "main")
        self.baseline = self.oid()
        hooks = self.root / "hooks"
        hooks.mkdir()
        hook = hooks / "pre-push"
        hook.write_bytes(GUARD.read_bytes())
        hook.chmod(hook.stat().st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)
        self.run_git("config", "core.hooksPath", str(hooks))

    def run_git(self, *args, cwd=None, check=True):
        result = subprocess.run(
            ["git", *args], cwd=cwd or self.repo, env=self.env,
            capture_output=True, text=True, encoding="utf-8", errors="replace",
        )
        if check and result.returncode:
            self.fail(f"git {' '.join(args)} failed:\n{result.stdout}{result.stderr}")
        return result

    def commit(self, filename, content):
        path = self.repo / filename
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding="utf-8")
        self.run_git("add", "--", filename)
        self.run_git("commit", "-m", f"Update {filename}")
        return self.oid()

    def oid(self, ref="HEAD", remote=False):
        return self.run_git("rev-parse", ref, cwd=self.remote if remote else None).stdout.strip()

    def push(self, *refs, accepted=True, atomic=True):
        args = ["push"]
        if atomic:
            args.append("--atomic")
        result = self.run_git(*args, "origin", *refs, check=False)
        if accepted:
            self.assertEqual(result.returncode, 0, result.stderr)
        else:
            self.assertNotEqual(result.returncode, 0, result.stderr)
            self.assertIn("README release guard:", result.stderr)
            self.assertEqual(self.oid("refs/heads/main", remote=True), self.baseline)
        return result

    def test_development_push_without_readme_is_allowed(self):
        self.commit("source.txt", "Development work\n")
        self.push("main")
        self.assertEqual(self.oid("refs/heads/main", remote=True), self.oid())

    def test_nested_readme_is_allowed(self):
        self.commit("docs/README.md", "Development notes\n")
        self.push("main")

    def test_readme_only_push_is_blocked(self):
        self.commit("README.md", "Unreleased claim\n")
        self.push("main", accepted=False)

    def test_readme_in_ancestor_commit_is_blocked(self):
        self.commit("README.md", "Unreleased claim\n")
        self.commit("source.txt", "Later development\n")
        self.push("main", accepted=False)

    def test_readme_edit_then_revert_is_blocked(self):
        self.commit("README.md", "Unreleased claim\n")
        self.commit("README.md", "Published release\n")
        self.assertEqual(self.run_git("diff", self.baseline, "HEAD", "--", "README.md").stdout, "")
        self.push("main", accepted=False)

    def test_readme_delete_is_blocked(self):
        self.run_git("rm", "README.md")
        self.run_git("commit", "-m", "Remove README")
        self.push("main", accepted=False)

    def test_readme_on_merged_branch_is_blocked(self):
        self.run_git("checkout", "-b", "feature")
        self.commit("README.md", "Unreleased feature\n")
        self.run_git("checkout", "main")
        self.commit("source.txt", "Other development\n")
        self.run_git("merge", "--no-ff", "-m", "Merge feature", "feature")
        self.push("main", accepted=False)

    def test_readme_edit_reverted_on_merged_branch_is_blocked(self):
        self.run_git("checkout", "-b", "feature")
        self.commit("README.md", "Unreleased feature\n")
        self.commit("README.md", "Published release\n")
        self.run_git("checkout", "main")
        self.commit("source.txt", "Other development\n")
        self.run_git("merge", "--no-ff", "-m", "Merge feature", "feature")
        self.push("main", accepted=False)

    def test_merge_of_source_only_branch_from_before_release_is_allowed(self):
        self.run_git("branch", "feature")
        self.commit("README.md", "New release\n")
        self.run_git("tag", "v1.2.3")
        self.push("main", "v1.2.3")
        self.run_git("checkout", "feature")
        self.commit("source.txt", "Development based on earlier release\n")
        self.run_git("checkout", "main")
        self.run_git("merge", "--no-ff", "-m", "Merge source changes", "feature")
        self.push("main")

    def test_new_lightweight_release_tag_is_allowed(self):
        self.commit("README.md", "New release\n")
        self.run_git("tag", "v1.2.3")
        self.push("main", "v1.2.3")
        self.assertEqual(self.oid("refs/tags/v1.2.3^{commit}", remote=True), self.oid())

    def test_new_annotated_release_tag_is_allowed(self):
        self.commit("README.md", "New release\n")
        self.run_git("tag", "-a", "v1.2.3", "-m", "Release 1.2.3")
        self.push("v1.2.3", "main")
        self.assertEqual(self.oid("refs/tags/v1.2.3^{commit}", remote=True), self.oid())

    def test_release_tag_at_old_commit_is_blocked(self):
        self.run_git("tag", "v1.2.3", self.baseline)
        self.commit("README.md", "Unreleased claim\n")
        self.push("main", "v1.2.3", accepted=False)

    def test_release_tag_at_readme_ancestor_is_blocked(self):
        self.commit("README.md", "New release\n")
        self.run_git("tag", "v1.2.3")
        self.commit("source.txt", "Later development\n")
        self.push("main", "v1.2.3", accepted=False)

    def test_prerelease_tag_is_blocked(self):
        self.commit("README.md", "Prerelease\n")
        self.run_git("tag", "v1.2.3-rc.1")
        self.push("main", "v1.2.3-rc.1", accepted=False)

    def test_tag_with_leading_zero_is_blocked(self):
        self.commit("README.md", "Unreleased claim\n")
        self.run_git("tag", "v01.2.3")
        self.push("main", "v01.2.3", accepted=False)

    def test_existing_tag_at_main_tip_does_not_authorize_push(self):
        self.commit("README.md", "Release already tagged separately\n")
        self.run_git("tag", "v1.2.3")
        self.push("v1.2.3")
        self.push("main", "v1.2.3", accepted=False)

    def test_force_updated_tag_does_not_authorize_push(self):
        self.run_git("tag", "v1.2.3")
        self.push("v1.2.3")
        self.commit("README.md", "Unreleased claim\n")
        self.run_git("tag", "-f", "v1.2.3")
        self.push("main", "+refs/tags/v1.2.3", accepted=False)

    def test_tag_to_tree_does_not_authorize_push(self):
        self.commit("README.md", "Unreleased claim\n")
        self.run_git("tag", "v1.2.3", "HEAD^{tree}")
        self.push("main", "v1.2.3", accepted=False)

    def test_other_branch_readme_push_is_allowed(self):
        self.run_git("checkout", "-b", "feature")
        self.commit("README.md", "Draft release\n")
        self.push("feature")
        self.assertEqual(self.oid("refs/heads/main", remote=True), self.baseline)

    def test_refspec_to_main_is_guarded(self):
        self.run_git("checkout", "-b", "feature")
        self.commit("README.md", "Draft release\n")
        self.push("feature:main", accepted=False)

    def rewind_released_readme(self):
        original = self.baseline
        self.commit("README.md", "New release\n")
        self.run_git("tag", "v1.2.3")
        self.push("main", "v1.2.3")
        self.baseline = self.oid()
        self.run_git("reset", "--hard", original)

    def test_force_rewind_of_readme_is_blocked(self):
        self.rewind_released_readme()
        self.push("+main", accepted=False)

    def test_force_rewind_with_new_release_tag_is_allowed(self):
        self.rewind_released_readme()
        self.run_git("tag", "v1.2.4")
        self.push("+main", "v1.2.4")

    def test_new_main_with_readme_requires_release_tag(self):
        self.run_git("update-ref", "-d", "refs/heads/main", cwd=self.remote)
        result = self.run_git("push", "origin", "main", check=False)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("README release guard:", result.stderr)
        self.run_git("tag", "v1.2.3")
        self.push("main", "v1.2.3")

    def test_new_main_without_readme_is_allowed(self):
        self.run_git("update-ref", "-d", "refs/heads/main", cwd=self.remote)
        self.run_git("checkout", "--orphan", "fresh")
        self.run_git("rm", "-rf", ".")
        self.commit("source.txt", "Initial development\n")
        self.push("fresh:main")

    def test_missing_remote_baseline_fails_closed(self):
        other = self.root / "other"
        self.run_git("clone", str(self.remote), str(other), cwd=self.root)
        self.run_git("config", "user.name", "Other developer", cwd=other)
        self.run_git("config", "user.email", "other@example.invalid", cwd=other)
        (other / "remote.txt").write_text("Remote-only commit\n", encoding="utf-8")
        self.run_git("add", "remote.txt", cwd=other)
        self.run_git("commit", "-m", "Advance remote", cwd=other)
        self.run_git("push", "origin", "main", cwd=other)
        self.baseline = self.oid("refs/heads/main", remote=True)
        self.commit("source.txt", "Local development\n")
        result = self.push("+main", accepted=False)
        self.assertIn("baseline is unavailable locally", result.stderr)


class Sha256ReadmePushGuardTests(ReadmePushGuardTests):
    """Run the same integration cases with 64-character object identifiers."""

    object_format = "sha256"


if __name__ == "__main__":
    unittest.main(verbosity=2)
