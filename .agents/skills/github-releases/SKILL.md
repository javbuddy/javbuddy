---
name: github-releases
description: Use when preparing a Javbuddy release on GitHub. Covers SemVer version bumps, changelog-based release notes, version tags, draft releases, and pre-release status.
---

# Javbuddy GitHub releases

Use this skill when preparing or managing a release for `javbuddy/javbuddy`. Follow `AGENTS.md` and `CHANGELOG.md` for project versioning rules. A release should be prepared as a GitHub draft first; publishing it is a separate action that needs explicit user authorization.

## Release conventions

The current release history establishes these conventions:

- Git tag: `v<major>.<minor>.<patch>` (for example, `v0.1.2`).
- GitHub release title: the tag itself, `v<major>.<minor>.<patch>` (for example, `v0.3.2`). Every release since `v0.2.0` uses this; only `v0.1.0`–`v0.1.2` were titled without the `v`.
- Release notes: the corresponding `CHANGELOG.md` entry, retaining its Keep a Changelog headings and bullets, always ending with a blank line and `Docker image: \`ghcr.io/javbuddy/javbuddy:<version>\`` (the version without the `v`).
- Releases are not marked as GitHub pre-releases. Only `v0.1.0`–`v0.1.2` were; every release since `v0.2.0` is a normal release, including those below `1.0.0`.

The `CI` workflow runs on published releases. It runs the formatting check, the unit tests on SQLite, the database-backed ones again on PostgreSQL (`test-postgres`) and the E2E tests, then builds and publishes the container. The release workflow first checks that the tag matches `<Version>` and that `CHANGELOG.md` has a dated section for it. It tags the image with the full SemVer version, and with `:X.Y`, `:X` and `:latest` where the release is the highest version of its minor, of its major and of all (`.github/scripts/release-tags.sh`); a pre-release gets only its full version tag. Running a release again never replaces its `:X.Y.Z`; it only sets the other tags that are still due. Pushes to `main` publish only `:edge` and `:sha-<short>`, never `:latest`. Creating a draft does not start that published-release workflow; publishing does.

## Prepare a release

1. Check `gh auth status`, confirm the repository with `gh repo view --json nameWithOwner,url`, and inspect `gh release list` plus the latest tag. Do not assume local tags or an old release list are current.
2. Determine the next version from the unreleased changes and SemVer policy in `AGENTS.md` and `CHANGELOG.md`. Use the version in `Directory.Build.props` as the current project version. If the requested release version or the required bump is unclear, ask rather than guess.
3. Confirm the release changes are complete and verified. The matching `CHANGELOG.md` section must be dated, and `Directory.Build.props` must contain the same version. Do not invent release notes that are absent from the changelog.
   Also check the two bundled components no tool watches, and report a newer version instead of updating it in the release: FFmpeg (`FFMPEG_VERSION` in the `Dockerfile`, against <https://ffmpeg.org/download.html> and its [security page](https://ffmpeg.org/security.html)) and Bootstrap (the banner of `Javbuddy/wwwroot/lib/bootstrap/dist/css/bootstrap.min.css`, against <https://github.com/twbs/bootstrap/releases>). Look at the last `Image scan` run too.
   If MediaInfo, Scalar or BlazorMonaco was updated since the last release, check whether the code bundled in it changed (`Source/ThirdParty` of MediaInfoLib, the license banners in Scalar's and Monaco's JavaScript), and update `THIRD-PARTY-NOTICES.md` and `THIRD-PARTY-LICENSES.txt` to match.
   - **`1.0.0` only: wording pass.** In the release commit, update the text that still describes the time before 1.0: the "Before 1.0.0" sentences in `docs/compatibility.md` and the intro of `CHANGELOG.md` (past tense), the pre-1.0 rules in `AGENTS.md` ("Versioning" and the commit types under "Git hygiene"), and "from 1.0 on" in the README's documentation list. Then search the docs for `1.0` for anything added since, and remove this step. Change wording only, not what `docs/compatibility.md` promises.
4. Confirm the release commit is available on GitHub and that no tag or release already uses the proposed version. Do not move or overwrite an existing tag/release.
5. Prepare notes from that exact changelog section. Keep its headings and bullets, omit the changelog's dated version heading, and append the Docker image line. Use `First release.` only for the first release, following `v0.1.0`'s format.
6. Create the release as a draft, without the pre-release flag. Set the tag to `v<version>`, title to `v<version>`, and target to the verified release commit. GitHub CLI can create a missing tag from the specified target commit.

Example draft, after substituting the actual version, release commit, and notes file (whose last line is the Docker image line):

```sh
gh release create v0.3.2 \
  --repo javbuddy/javbuddy \
  --title v0.3.2 \
  --notes-file /tmp/javbuddy-release-notes-0.3.2.md \
  --target <release-commit> \
  --draft
```

Add `--prerelease` only when the user explicitly asks for a preview release. Keep `--draft` until the user authorizes publishing.

## Patches for an older line, and running a release again

A release runs the workflow of its own tagged commit, so only releases after `0.21.0` protect the image tags.

- **Never run the workflow of a release up to `0.21.0` again.** It replaces that release's image and moves `:latest` back to it.
- **A patch branched from `0.21.0` or earlier** first brings over `.github/workflows/ci.yml`, `.github/scripts/`, `THIRD-PARTY-LICENSES.txt` and the `Dockerfile` from `main`. Without them, publishing it moves `:latest` back to the older version. Then check that the image builds.
- Running a later release again is safe. Do so when a release has no image: until then the workflow of an older release warns that it doesn't count that version.

## Verify and hand off

After creating the draft, inspect it with `gh release view v<version> --repo javbuddy/javbuddy` and confirm the title, tag, target, notes, draft state, and pre-release state. Report the draft URL and any remaining steps.

Do not publish the draft, move/delete tags, or modify an existing release unless the user explicitly authorizes that action. Publishing a release triggers CI and publishes container images, so make publishing a deliberate separate step. When authorized, publish with:

```sh
gh release edit v<version> --repo javbuddy/javbuddy --draft=false
```
