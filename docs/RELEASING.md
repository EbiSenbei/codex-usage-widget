# Releasing

This fork packages `AgentUsageWidget.exe` in
`artifacts/release/agent-usage-widget-win-x64.zip`. The assembly name changed;
the project path and version source remain `src/CodexUsageWidget/CodexUsageWidget.csproj`.
Local packaging does not publish anything. Do not reuse upstream tags for a modified
fork release; choose a new version and tag when a release is explicitly requested.

## Bundled Codex CLI

`scripts/publish.ps1` downloads the official standalone Windows CLI archive pinned
in `third-party/codex/bundle.json`, checks SHA-256, and packages it as
`codex/codex.exe` with the upstream Apache-2.0 LICENSE, NOTICE, and bundled dependency
notices. It does not copy any authentication or machine-specific configuration.
The application's MIT license remains separate. Downloads are cached under
`artifacts/codex-cache`; a checksum mismatch fails packaging rather than running
an unverified binary. Runtime never downloads executables.

To update the fallback, choose an official stable release, update both architecture
asset names and SHA-256 values in `bundle.json`, and refresh LICENSE/NOTICE from
that exact upstream tag. Run the repository checks, package using `scripts/publish.ps1`,
and validate real `initialize` and `account/rateLimits/read` behavior, including a
PC without an installed CLI. Validate x64 on Windows and arm64 on arm64 Windows
before claiming support for that bundle version. No version is guaranteed to work
indefinitely against the online service.

An existing portable installation can update only its fallback: exit the widget
and replace the entire `codex/` folder with the folder from a newly validated
package for the same architecture. Keep the executable, notices, and metadata
together; restart and confirm the version in Settings when the fallback is selected.
Do not replace the user's globally installed Codex or modify their login files.

Local validation on 2026-10-29 (Windows x64): restore, Release build and all 266
tests passed. Both the installed CLI and bundled 0.165.0 completed real app-server
initialization and rate-limit reads. The packaged widget selected the installed
CLI on startup. The Settings CLI section's Japanese layout and wrapping were
visually checked using the existing usage preview mode; populated source/version/path
text is covered by the WPF test. Process-based regression tests cover missing and
incompatible installed CLIs, bundled fallback, and authentication errors without
switching. The original failure (no PATH/npm CLI, desktop CLI present) is covered
by a locator regression test. ARM64, alternate DPI and multiple monitors were not
manually validated for this change.

Taskbar-label follow-up on the same date: all 268 tests passed, including the
enabled-by-default preference, persistence across store instances, checkbox events,
and Japanese `Codex残66%` text. A separate Windows UI check using the production
Settings control and label content verified the new toggle layout and OFF/ON
hide/show behavior without stopping the user's running widget. Native taskbar
positioning, alternate DPI and multi-monitor shell states were not revalidated.

GitHub Releases are created automatically from version tags. The project version
in `src/CodexUsageWidget/CodexUsageWidget.csproj` is the release version source of
truth.

## Publish a version

1. Update `<Version>` in `CodexUsageWidget.csproj`.
2. Commit and push the change to `master`.
3. Wait for the CI workflow to pass.
4. Create and push an annotated tag matching the project version:

   ```powershell
   git tag -a v1.1.0 -m "Release v1.1.0"
   git push origin v1.1.0
   ```

The release workflow validates that the tag and project version match, runs the
test suite, creates the self-contained Windows x64 package, generates its SHA-256
checksum, and publishes both files on GitHub Releases.

Release tags identify immutable published versions and must not be moved or
reused. If a release needs a correction, publish a new patch version instead.

If pushing a tag does not start the Release workflow, run the same workflow
manually against `master`, supplying the existing tag:

```powershell
gh workflow run release.yml --ref master -f tag=v1.7.2
```

The manual run checks out that tag and performs the same version validation,
tests, packaging, and publishing steps. Do not run it for an already published tag.
