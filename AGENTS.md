# DriveChat for agents working on it

`.\build.ps1` runs the tests and publishes `dist\`. CI (`.github/workflows/ci.yml`) runs it on every
pull request and push to `master`.

`.\bench.ps1` measures a chat with 1,000 to 10,000 messages (load, refresh, sizes); it is not part of the build.

## Releasing (maintainer only)

1. Set `<Version>` in `Directory.Build.props` and add `.github/release-notes/vX.Y.Z.md` (see the
   [README there](.github/release-notes/README.md)) on `master`.
2. Push the tag `vX.Y.Z`. `release.yml` tests and builds, then waits for signing.
3. Run `gh release-signing approve -Tag vX.Y.Z` and type the SimplySign phone code. The signing
   job (in [gh-release-signing](https://github.com/kkolodziejczak/gh-release-signing)) signs
   both builds of `DriveChat.exe` (portable and requires-dotnet10) in one approval.
4. Review the draft release, then publish it.

A manual run of `release.yml` from a branch builds unsigned test files and never signs or
releases.

### Starting the approval for the owner

<!-- Shared with every repository that signs through gh-release-signing; keep it identical to the
     copy in that repository's README ("Instructions for agents"). -->
As soon as you start a release run (push the tag or start the workflow), also start the approval
script for the owner; don't wait for the build, and don't ask them to run it. It follows the run
and prompts the owner when signing needs them. Open it in its own window, from this repository's
folder:

```powershell
Start-Process powershell.exe -WorkingDirectory (Get-Location) -ArgumentList '-NoExit', '-Command', 'gh release-signing approve -Tag vX.Y.Z'
```

- Pass `-RunId <id>` after a rerun, and `-Workflow <file>` when the calling workflow is not
  `release.yml`.
- If `gh extension list` does not show `release-signing`, run `Approve-ReleaseSigning.ps1` from a
  local clone of gh-release-signing instead (`-NoExit -ExecutionPolicy Bypass -File <path> …`),
  still with this repository's folder as the working directory.
- Never answer its prompts or type the code yourself. Tell the owner the window is open, then wait
  for the run to finish in the background and report its result.

### One-time setup

The `code-signing` environment (owner as required reviewer; `v*.*.*` tags and `master`) needs the
secrets `CERTUM_EMAIL` and `MAILBOX_TOKEN`, and this repository must be on that token's access
list. See the gh-release-signing README.
