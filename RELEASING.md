# Releasing Egami

This is the checklist for maintainers. A release is a tag: pushing it runs
[.github/workflows/release.yml](.github/workflows/release.yml), which tests, packs and pushes to nuget.org once a maintainer
approves the run. A published version cannot be replaced, so do everything else before you tag.

## Versions and tags

| Packages | Version set in | Tags |
| --- | --- | --- |
| The release train: Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic, Egami.Formats.Extended, Egami.Cli | `EgamiVersion` in `Directory.Build.props` | `v<version>`, one tag for all eight |
| Egami.Cli.Host | `EgamiVersion` too | `Egami.Cli.Host-v<version>` |
| Egami.Video, Egami.Video.H264, Egami.Video.Hevc, Egami.Video.Drawing, Egami.Video.Cli | `EgamiVideoVersion` in `Directory.Build.props` | `<package>-v<version>`, one tag per package |
| Egami.Barcodes, Egami.Metafiles, Egami.Fonts.Substitutes, Egami.SystemDrawing, Egami.VectorFormats, Egami.Video.Hardware | `<Version>` in the project file | `<package>-v<version>` |

Never set a version in the project file of a package that takes `EgamiVersion` or `EgamiVideoVersion`. The tag must match the
version of the project at the tagged commit, or the run stops. A version with a suffix, such as `1.8.0-preview.1`, is a
preview.

A package that only other Egami packages and tools use sets `<EgamiUnlisted>true</EgamiUnlisted>` in its project file
(Egami.Css and Egami.Cli.Host). nuget.org cannot take a package unlisted, so the workflow unlists that version right after
the push. It stays out of search but still restores as a dependency.

## 1. Decide what to release

- [ ] See what changed in each package since its last tag: `git log --oneline <last tag>..origin/main -- src/<package>`.
      Do this in a full clone with the tags (`git fetch --unshallow --tags` in a shallow one), or the count is wrong.
      The train releases together. Release another package only when it changed.
- [ ] Check what each package will depend on. A project reference becomes a dependency on the version in the repository, so
      that version must be on nuget.org already or be part of this release. If a referenced package changed since its last
      release and the package you release needs the change, give the referenced one a new version and release it too.
- [ ] Egami.Metafiles, Egami.SystemDrawing and Egami.VectorFormats are packed against the current `EgamiVersion`. Release
      them right after the train, from the same commit. Between trains, release one only if it uses nothing added since the
      last train.
- [ ] Some packages are packed against released versions, pinned by `VersionOverride` in their project files: Egami.Barcodes,
      Egami.Fonts.Substitutes, Egami.Video, Egami.Video.Hevc and Egami.Video.Drawing. If one needs newer API, first release
      the dependency, then raise the pin. Remove the `#if !EGAMI_RELEASED_DEPENDENCIES` guards that the new pin makes
      unnecessary.
- [ ] Read every `*REMOVED*` line in the `PublicAPI.Unshipped.txt` files. Removing or changing released API is a breaking
      change and needs the maintainer's agreement.
- [ ] Compare each package with its last release, which also finds what the API files do not, such as a member added to an
      interface. Download the released package from
      `https://api.nuget.org/v3-flatcontainer/<id>/<version>/<id>.<version>.nupkg` (id in lower case), then:
      `dotnet pack src/<package> -c Release -o artifacts/nuget -p:UseReleasedDependencies=true -p:EnablePackageValidation=true -p:PackageValidationBaselinePath=<path to the nupkg>`.
      A `CP` error is a breaking change.

## 2. Prepare the release pull request

- [ ] Raise the versions.
- [ ] Set the version, in both places, in `src/Egami.Cli/.mcp/server.json` (train) or
      `src/Egami.Video.Cli/.mcp/server.json` (video). A test checks the first one; nothing checks the second.
- [ ] For the train, update the MCP snapshot and check that only the version changed:
      `EGAMI_UPDATE_SNAPSHOTS=1 python tools/test.py cli` (in PowerShell: `$env:EGAMI_UPDATE_SNAPSHOTS=1; python tools/test.py cli`).
- [ ] For a stable version, move the lines of `PublicAPI.Unshipped.txt` into `PublicAPI.Shipped.txt` in each released
      package. Keep the `#nullable enable` line in both. For a `*REMOVED*` line, delete that member from the shipped file and
      drop the line. Previews and packages at 0.x keep their API in the unshipped file.
- [ ] Update the docs that name versions or preview status: [docs/articles/packages.md](docs/articles/packages.md), the
      "Version compared" row and feature cells in [docs/articles/compare.md](docs/articles/compare.md), `README.md` and the
      package READMEs. `git grep -n "<old version>" -- ':!CHANGELOG.md'` finds most of them.
- [ ] Do not edit `CHANGELOG.md`. Release notes come from pull request titles.
- [ ] If a release changes what existing code gets (pixels, bytes, exceptions, limits), say so in
      `docs/articles/upgrading-<version>.md`, as [Upgrading to 1.8](docs/articles/upgrading-1.8.md) does. Add it to
      `docs/articles/toc.yml`, link it from `packages.md` and run `python tools/make-llms-txt.py`. Pull request titles do not
      say this.

## 3. Check

On the release branch:

```sh
dotnet build Egami.slnx -c Release
dotnet format Egami.slnx --verify-no-changes
python tools/run-tests.py               # includes the slow tests
python tools/run-tests.py --timing      # on a quiet machine
python tools/check-docs.py src/Egami    # and once for each other released package
```

- [ ] All of the above pass, and so do the allocation-budget tests ([CONTRIBUTING.md](CONTRIBUTING.md#building-and-testing)).
- [ ] Speed and allocations are no worse than at the last release tag (benchmarks, on a quiet machine).
- [ ] Each released package packs, and the dependency versions in its `.nuspec` are the ones you expect:
      `dotnet pack src/<package> -c Release -o artifacts/nuget -p:UseReleasedDependencies=true`

## 4. Merge and tag

- [ ] Merge the release pull request, and wait for CI on `main` to pass. A push to `main` runs the platforms and SIMD
      variants that pull requests skip.
- [ ] Label merged pull requests that lack a label (`enhancement`, `bug`, `documentation`, `dependencies`). The labels group
      the release notes.
- [ ] Create an annotated tag on the merge commit for each release, and **push each tag with its own `git push`**. GitHub
      starts no workflow when more than three tags arrive in one push.

```sh
git fetch origin
git tag -a v1.2.3 -m "Egami 1.2.3" <merge commit>
git push origin v1.2.3
```

Tag in dependency order: the train first, then Egami.Cli.Host, Egami.Barcodes and Egami.Metafiles, then Egami.SystemDrawing
and Egami.VectorFormats. For video: Egami.Video first, then H264, Hevc, Drawing, Cli and Hardware.

- [ ] Approve each run: **Actions → Release → Review deployments → nuget**. Approve a dependency before the packages that
      need it.

### If a run fails

- A flaky test or a runner problem: re-run the failed jobs. The `nuget` job asks for approval again.
- A real fault before the **Publish** step: nothing is on nuget.org yet. Fix it in a pull request, delete the tag
  (`git push origin :refs/tags/v1.2.3`, then `git tag -d v1.2.3`) and tag the new merge commit.
- A push that stopped halfway: re-run. Packages already there are skipped.
- A fault after a package is on nuget.org: leave the tag where it is and release a new patch version.
- A native build or the GitHub release failed after the NuGet push: re-run the failed jobs only.

## 5. After the release

- [ ] Every package shows the new version on nuget.org (indexing takes a few minutes).
- [ ] Egami.Css and Egami.Cli.Host do not show as listed. If the run warned that it could not unlist, run the command from
      the run's summary.
- [ ] A `v` tag made a GitHub release with three native `egami` builds (Windows, Linux, macOS). Read the notes and put a
      link to the upgrade page on top, with any breaking change in one line. A preview is marked as a pre-release. Package tags
      make no GitHub release.
- [ ] The tool installs and reports the version: `dotnet tool update -g Egami.Cli --version <version>`, then
      `egami --version`.
- [ ] Projects that depend on Egami, such as [Egap](https://github.com/inexin/Egap), can now raise their versions.

The documentation site is built from `main`, so merging the release pull request updates it; the tag does not.

## Setup

This is done once. The repository holds no NuGet API key: nuget.org trusted publishing gives the run a short-lived one.

- A trusted publishing policy on nuget.org names this repository, `release.yml` and the `nuget` environment. It must allow
  unlisting as well as pushing.
- The GitHub `nuget` environment requires a maintainer's approval.
- The repository secret `NUGET_USER` holds the nuget.org account name.

For a new package, add `tests/<package>.Tests` (a release with no tests stops), a README and an icon
(`branding/nuget/<package>.png`). A package with its own tag needs no workflow change. A package that joins the train goes
into the package list in `release.yml`, its header comment and the GitHub release text.
