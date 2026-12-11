# Publishing critterstack to nuget.org

critterstack ships as **one package**: `critterstack`, a .NET global tool (`dotnet tool install -g critterstack`,
invoked as `critterstack`). Nothing else in the tree is packable — `Directory.Build.props` sets
`IsPackable=false` and only `src/CritterStack/CritterStack.csproj` opts back in.

## Versions

The first version on nuget.org was **1.0.0-alpha.1** (2026-12-10, tag `v1.0.0-alpha.1`; 0.5.0 was planned and never
shipped). The next is **1.0.0**, the first stable release, already in `Directory.Build.props`. A stable version is what
`dotnet tool install -g critterstack` finds with no flag, so the install snippets carry no `--prerelease`; a later
pre-release would need it again, and the snippets with it. `<AssemblyVersion>` stays pinned at 0.6.0.0 whatever
`<Version>` says (the comment in `Directory.Build.props` says why). The release's notes are
`docs/guide/release-notes.md`, which is also what the GitHub release's notes should say.

critterstack ships against the .NET 11 release train's Critter Stack set (WolverineFx, JasperFx, Fisher, Bobcat), so
the pins in `Directory.Packages.props` move to that set before the tag.

## Releases run in CI, never from a laptop

`.github/workflows/publish.yml` is the only thing that pushes to nuget.org. Bump `<Version>` in
`Directory.Build.props`, then either push a matching `v*` tag or run the workflow from the
Actions tab. A local `dotnet nuget push` skips the suites, can ship a working tree nobody can
reproduce, and puts the org's NuGet key on a developer machine — so it is not how critterstack ships.

The workflow gates the release on the full `dotnet test` run (both spec suites included) and the frontend tests;
refuses a tag that disagrees with `<Version>`; logs in to NuGet by trusted publishing only after the suites and the
smoke (see below); and, after
pushing, polls the flat container until the version is actually downloadable — because
`--skip-duplicate` makes a swallowed push and a genuine duplicate look identical, which is how
Bobcat.Console 0.11.0 sat invisible in validation until a consumer hit "not found"
(bobcat#224).

## Packing (what the workflow does, and what to run locally to inspect a package)

```bash
dotnet pack src/CritterStack -c Release -p:EmbedFrontend=true -o artifacts/nupkg
```

`EmbedFrontend=true` is **not optional for a published package**. It runs `npm ci && npm run
build` and embeds `dist/` as resources. A pack without it fails at once with an error naming the
flag (`RefuseHollowPack`), rather than a hollow tool or, as it once did, a warning and no package.
The target errors out if the frontend build left no `dist/index.html`. The package carries one target framework,
net11.0 (critterstack#77).

To install a build of this checkout on your own machine, see
[A build of your own](/guide/installation#a-build-of-your-own): `./build.sh PackLocal`.

Verify before pushing — these are the things nuget.org validates and the things that are easy
to get silently wrong:

```bash
unzip -p artifacts/nupkg/critterstack.1.0.0.nupkg critterstack.nuspec | grep -E "license|icon|readme|version"
unzip -l artifacts/nupkg/critterstack.1.0.0.nupkg | grep -iE "LICENSE|\.png|README"
```

Expect `<license type="expression">MIT</license>`, `<icon>critterstack-icon-128.png</icon>`,
`<readme>README.nuget.md</readme>`, and all three files present at the package root. The assembly inside is still
`CritterStack.dll`: the package and the command are named critterstack, the project and its assembly are not (yet).

⚠️ Note the absence of `--no-build`, in the workflow and here. The target that builds the SPA
and adds it as `EmbeddedResource` runs `BeforeTargets=BeforeBuild`. With `--no-build` it never runs — and neither does the guard that
errors when `dist/index.html` is missing — so the tool would ship serving no UI and nothing
would say so.

## The pack-then-run smoke

```bash
./build.sh PackSmoke
```

The tool as a stranger gets it. It packs with the SPA embedded into
`artifacts/smoke-feed`, checks `CritterStack.dll` in the package carries `wwwroot/index.html`, evicts
that version from `~/.nuget/packages`, installs the package from the folder feed alone into a
clean `DOTNET_CLI_HOME` and a throwaway `NUGET_PACKAGES`, runs `critterstack setup --dry-run` (which
must write nothing), boots the server on a free port with every data path in a temp folder,
and asks the SPA, a deep link, the run console's page (`/runs`, under critterstack's shell) and its stylesheet,
`GET /api/about`, the console's `/api/ping` and the MCP endpoint (`initialize`, `tools/list`) whether they answer. Then it runs `critterstack setup` for real
into the temp folders against the running server. ~30s on a warm `node_modules`.

⚠️ **The cache eviction is the point, not tidiness.** Once a version is extracted into
`~/.nuget/packages`, restore satisfies it from there and never reads the feed, so a smoke on a
warm box tests whatever was cached. CritterWatch proved that both ways (its #997): a warm cache
reported a broken package as booting healthy. The throwaway `NUGET_PACKAGES` makes the install
cold whatever the box holds.

`publish.yml` runs it in place of a bare pack and **pushes the package it tested**, from
`artifacts/smoke-feed`. Once the version is downloadable, `./build.sh PublishedSmoke` runs the
same install and boot against nuget.org alone: the package a stranger restores.

## Pushing

The workflow pushes with `--skip-duplicate` and then verifies the version is live. The push is
irreversible in the way that matters: a version can be unlisted but never replaced, and the id
is claimed permanently once accepted.

## License

MIT, declared with `PackageLicenseExpression` in `Directory.Build.props`. `LICENSE.txt` at the
repository root is packed at the package root as well.

## The NuGet key

`publish.yml` uses NuGet trusted publishing: the `NuGet/login` step trades the run's GitHub OIDC token for a
short-lived key, under a trusted publishing policy on nuget.org that names this repository and `publish.yml`. ⚠️ The
`critterstack` package id needs that policy before the first publish; one made for another package does not cover it.

## Icon

`src/CritterStack/critterstack-icon-128.png` is the JasperFx company avatar at 128px, because NuGet does not accept SVG
icons and critterstack has no mark of its own yet (see `docs/BRAND.md`). Make it from `src/CritterStack.FrontEnd/public/jasperfx-avatar.png` with
`sips -z 128 128 src/CritterStack.FrontEnd/public/jasperfx-avatar.png --out src/CritterStack/critterstack-icon-128.png`. A critterstack mark replaces the avatar in the web UI,
the docs preview and this export together.

## The package README

The nuget.org package page shows `src/CritterStack/README.nuget.md`, packed at the package root and named by
`PackageReadmeFile` in `CritterStack.csproj`. It is not the repository `README.md`, which opens with the avatar at
`docs/public/jasperfx-avatar.png`: a relative path nuget.org cannot resolve, so it would render a broken image. Keep the
package README to what nuget.org renders: no images (or only absolute https ones), no HTML, and only absolute https
links. It changes on nuget.org only with the next published version.
