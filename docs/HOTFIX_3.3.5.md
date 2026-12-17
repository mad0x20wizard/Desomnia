# Desomnia 3.3.5: Duo 1.6.1 compatibility

Prepared on 2026-12-17 in the independent clone
`C:\Users\Wizard\Projekte\Desomnia-3.3.5`, branch `hotfix/3.3.5`.
Base: `v3.3.4` (`9dee4eae5bd570139d0719f5ba224c1ff56cb61e`).
The rewrite checkout and its independent WinForms library are not used as build outputs.

## Changes

Fixes [GitHub issue #5](https://github.com/mad0x20wizard/Desomnia/issues/5).

- Duo 1.6.1 instance events are matched by exact instance name in the **second**
  event-data field (`Properties[1]`). The first field is a human-readable message.
  Missing, null, empty or unknown identities are rejected; message text, display
  names, substrings and later properties cannot identify an instance.
- Headless Windows sessions are associated with a Duo instance by username only
  when that username belongs to exactly one configured instance. This backports
  the rewrite's headless matching rule without its watcher/lifetime redesign.
  The entire active context's settings are checked, including instances not yet
  tracked during startup.
- Older client-name/username session matching and the watcher version selection
  remain supported. No XML migration or polling configuration change is needed.

The existing `ISession.IsHeadless` implementation recognizes a Windows station
named `Headless`. A shared username cannot identify a headless instance; use
distinct Windows accounts for that association. Event-log state tracking still
uses the precise instance name.

## Validation

Windows x64, SDK 11.0.101, .NET 10.0.16 runtime:

| Check | Result |
| --- | --- |
| Untouched v3.3.4 Duo suite | 51 passed, 26 failed, 0 skipped |
| New event/session regressions | 30 passed, 0 failed |
| Complete Duo suite after fix | 81 passed, the same 26 failed, 0 skipped |
| Full solution restore/build | Succeeded, 0 build errors |
| Release-mode plugin publish | Succeeded; file version 3.3.5.0 |

The failed-test name sets before and after the patch are identical. In the
baseline, 25 failures originate from the existing event-log fixture expecting
`<Watcher>k__BackingField` / `_channel`, which v3.3.4 does not expose.
The remaining failure is
`UsageMigrationTests.OnlyAggregateDuoDemandIsRenamedToUsage`
(expected `sleepless`, observed null). These are not new failures from this patch.

Build warnings include existing NuGet advisories for the 10.0.10
System.Security.Cryptography.Pkcs/Xml dependencies and WinForms analyzer warnings.
Dependencies were kept at the stable release versions.

Logs and TRX results are local, ignored files in `artifacts/validation/`.
The new tests simulate native event-log/WTS I/O; no live Duo, capture, suspend or
cross-platform CI run has been performed. Before publishing, verify demand start,
idle stop, session association and restart with a real Duo 1.6.1 installation.

Commands:

```powershell
dotnet restore Desomnia.sln
dotnet build Desomnia.sln --no-restore --verbosity minimal
dotnet test tests/DuoStreamIntegration.Tests/DuoStreamIntegration.Tests.csproj --no-restore --verbosity minimal --filter 'FullyQualifiedName~PreciseEventWatcherTests|FullyQualifiedName~Duo161SessionTests'
```

The local publish smoke check supplied
`-p:DisableGitVersion=true -p:Version=3.3.5`; it did not create a release tag.
An untagged ordinary build still derives version 3.3.4 from the base tag.

## Publish through the existing pipeline

No main-branch revert, merge, default-branch change or workflow modification is
needed. [GitHub's push event](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#push)
supports workflows outside the default branch. The workflow at the tagged commit
is used; `actions/checkout@v4` defaults to the triggering ref.

The existing [publish workflow](../.github/workflows/publish.yml) triggers on
`push.tags: v*`, with no branch restriction. `v3.3.5` is a stable tag because
it contains neither `-alpha` nor `-beta`. Assembly versions come from
`Directory.Build.props`, while installer/package/archive names come from
`github.ref_name`.

The source remote is `git@lab.madwizard.de:tools/desomnia.git`. On preparation,
it and GitHub both advertised v3.3.4 at the base hash above and main at
`4888263f126d98ca76de838b1bed7ae1e403d099`; neither advertised v3.3.5 or
hotfix/3.3.5. The workflow documents that the repository is mirrored from an
external origin. Mirror configuration was not inspected.

After review and live verification, run from this clone:

```powershell
Set-Location C:\Users\Wizard\Projekte\Desomnia-3.3.5
git switch hotfix/3.3.5
git status --short
git log --oneline v3.3.4..HEAD

# Publish just the maintenance branch for review.
git push -u origin hotfix/3.3.5

# Publication step: create the stable tag on the reviewed hotfix commit.
git tag -a v3.3.5 -m "Desomnia 3.3.5: Duo 1.6.1 compatibility" hotfix/3.3.5
git push origin refs/tags/v3.3.5
```

The tag push starts publication once the tag reaches GitHub through the existing
mirror. Confirm it arrived with:

```powershell
git ls-remote https://github.com/mad0x20wizard/Desomnia.git refs/tags/v3.3.5 'refs/tags/v3.3.5^{}'
git rev-parse 'v3.3.5^{}'
```

The peeled remote tag must equal the local reviewed commit. If the mirror does
not propagate the new branch/tag, update its filter or push these explicit refs
to GitHub through the established publishing account. Do not force-push main or
use a wholesale mirror push from this local clone.

Monitor the [Release workflow](https://github.com/mad0x20wizard/Desomnia/actions/workflows/publish.yml).
The existing pipeline publishes Windows installers, Linux archives and plugin
ZIPs, and also runs Docker (including mutable latest/major/minor tags), Homebrew
and stable Cloudsmith publication. These jobs retain their existing dependency
structure; publication is not one atomic transaction. A plugin-only release
would require a separate workflow change.

The existing cleanup compares versions and removes only older prerelease
release entries. Newer 3.4.0 prereleases and their tags survive a 3.3.5 release.

## Suggested release notes

DuoStreamIntegration now supports Duo 1.6.1 event payloads by reading the
instance name from the dedicated second event-data field. This fixes missed
start/stop notifications and repeated stop timeouts reported in #5. Headless
Duo sessions can now be associated with instances when their Windows usernames
are unique. Existing polling and older Duo support remain available.

The event-field correction should also be applied to the rewrite in a separate
task; this preparation deliberately changes only the stable hotfix clone.
