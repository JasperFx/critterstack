# Publishing Stoat to nuget.org

Stoat ships as **one package**: `Stoat`, a .NET global tool (`dotnet tool install -g Stoat`,
invoked as `stoat`). Nothing else in the tree is packable — `Directory.Build.props` sets
`IsPackable=false` and only `src/Stoat/Stoat.csproj` opts back in.

## 0.6.0

0.6.0 is the second public preview: everything since 0.5.0 (stoat#100 to #276), summed up for users
in `docs/guide/release-notes.md`, which is also what the GitHub release's notes should say.

## 0.5.0: the first public preview

**0.5.0 is Stoat's first public preview**, released beside CritterWatch 1.1 (stoat#174). It is
installed with `dotnet tool install -g Stoat` and wired with `stoat setup`. It is still 0.x in
substance: the tool works and the coordination model is real.

It ships against the same Critter Stack set CritterWatch 1.1 ships with (WolverineFx, JasperFx,
Fisher, Bobcat), so the pins in `Directory.Packages.props` move to that set before the tag.

## Releases run in CI, never from a laptop

`.github/workflows/publish.yml` is the only thing that pushes to nuget.org. Bump `<Version>` in
`Directory.Build.props`, then either push a matching `v*` tag or run the workflow from the
Actions tab. A local `dotnet nuget push` skips the suites, can ship a working tree nobody can
reproduce, and puts the org's NuGet key on a developer machine — so it is not how Stoat ships.

The workflow gates the release on the full `dotnet test` run, the **spec suite** (which
`dotnet test` silently skips — see CLAUDE.md), and the frontend tests; refuses a tag that
disagrees with `<Version>`; fails fast when `NUGET_API_KEY` is empty
(see below); and, after
pushing, polls the flat container until the version is actually downloadable — because
`--skip-duplicate` makes a swallowed push and a genuine duplicate look identical, which is how
Bobcat.Console 0.11.0 sat invisible in validation until a consumer hit "not found"
(bobcat#224).

## Packing (what the workflow does, and what to run locally to inspect a package)

```bash
dotnet pack src/Stoat -c Release -p:EmbedFrontend=true -o artifacts/nupkg
```

`EmbedFrontend=true` is **not optional for a published package**. It runs `npm ci && npm run
build` and embeds `dist/` as resources; `IsPackable` is gated on the same flag, so a pack
without it produces nothing rather than a hollow tool. The target errors out if the frontend
build left no `dist/index.html`.

Verify before pushing — these are the things nuget.org validates and the things that are easy
to get silently wrong:

```bash
unzip -p artifacts/nupkg/Stoat.0.6.0.nupkg Stoat.nuspec | grep -E "license|icon|version"
unzip -l artifacts/nupkg/Stoat.0.6.0.nupkg | grep -iE "LICENSE|\.png"
```

Expect `<license type="expression">MIT</license>`, `<icon>stoat-icon-128.png</icon>`, and both
files present at the package root.

⚠️ Note the absence of `--no-build`, in the workflow and here. `IsPackable` is gated on
`EmbedFrontend`, and the target that builds the SPA and adds it as `EmbeddedResource` runs
`BeforeTargets=BeforeBuild`. With `--no-build` it never runs — and neither does the guard that
errors when `dist/index.html` is missing — so the tool would ship serving no UI and nothing
would say so.

## The pack-then-run smoke

```bash
./build.sh PackSmoke
```

The tool as a stranger gets it (stoat#174). It packs with the SPA embedded into
`artifacts/smoke-feed`, checks `Stoat.dll` in the package carries `wwwroot/index.html`, evicts
that version from `~/.nuget/packages`, installs the package from the folder feed alone into a
clean `DOTNET_CLI_HOME` and a throwaway `NUGET_PACKAGES`, runs `stoat setup --dry-run` (which
must write nothing), boots the server on two free ports with every data path in a temp folder,
and asks the SPA, a deep link, `GET /api/about`, the receiver's `/api/ping` and the MCP
endpoint (`initialize`, `tools/list`) whether they answer. Then it runs `stoat setup` for real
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

`publish.yml` reads `NUGET_API_KEY` and fails fast when it is empty. JasperFx keeps it as an
organisation secret; on a GitHub Free organisation those reach public repositories only, which
this one is. A repository secret of the same name takes precedence:

```bash
gh secret set NUGET_API_KEY --repo JasperFx/critterstack
```

## Icon

`src/Stoat/stoat-icon-128.png` — a 128px PNG export of `docs/public/avatar-circle.svg`, because
**NuGet does not accept SVG icons**. Regenerate it from the SVG (the brand's source of truth,
see `docs/BRAND.md`) by rendering with `qlmanage` at 512 and downsizing with `sips` to 128; the
csproj comment carries the exact invocation. 128px keeps the accent S legible — below the
brand's 24px floor the badge becomes `mark.svg`, silhouette only.

## Known gap: no package README

`dotnet pack` warns that the package has no readme, and it currently ships without one. The
repository `README.md` opens with `![Stoat](docs/public/banner.svg)` — a relative path that
nuget.org cannot resolve, and the repository is private so a raw URL would 404. Shipping it
as-is would render a broken image on the package page. Fix by adding a package-specific readme
with no images (or with images hosted somewhere public) before the next release.
