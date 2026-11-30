# The Event Model

The system drawn as an [Event Model](https://eventmodeling.org) — slices on a timeline, grouped
into chapters, with the specifications bound to each one and the run evidence that says whether
they pass.

critterstack's **Event Model** page (<http://localhost:5525/event-model>) draws it, with the same renderer as
`bobcat ui` and CritterWatch, from the model pushed to critterstack's address, 5525, which is where every Bobcat producer
pushes by default. critterstack composes Bobcat's run console, so there is no second canvas to keep in step, and the page
adds what only critterstack has: the tools' [warnings](#what-the-tools-could-not-decide), the producers'
[halves](#the-halves-and-a-stale-one), and the slice a plan card's ⚠ badge opens.

## Where the model comes from

Nobody draws it by hand in critterstack. The model is **assembled from producers that each see part of the
system**, and merged.

| Producer | What it knows |
|---|---|
| **A running Wolverine application** | Its handler chains and HTTP routes (commands, handlers, emitted events, messages, read models), plus any slices declared in code ahead of their implementation, such as the ones `critterstack import-event-model` writes. |
| **The store** | One `View` slice per registered projection, named after the document type, carrying the events it really applies. |
| **A Bobcat spec assembly** | The slices its specs are bound to (`[BobcatSpec]`, `[BobcatSlice]`) and the specifications bound to each. |

Each pushes what it can see, under a **source name**, and `PUT /api/event-model/{source}` replaces
only that source. `GET` serves the merge.

Merging is **by model name**, which is why `[assembly: EventModelName("…")]` matters: the
Wolverine-derived model is named for the service, so a spec assembly called `MyApp.Tests` never
joins the chains it describes unless it declares the service's name. Slices merge by *slice* name
within that, so a spec bound to a `View` slice joins the store's only if it names the document type
exactly.

## Getting a model in

**From a running application**, whose host exports its own descriptor to critterstack on 5525:

```bash
dotnet run --project src/MyApp -- event-model --url http://localhost:5525/api/event-model
```

**Live, as you edit**: Bobcat's watch command pushes the model on each rebuild to the console on 5525, critterstack's
when it is running:

```bash
bobcat watch-event-model src/MyApp
```

**From a board export**, with `critterstack import-event-model`. The import writes the model into your codebase as C#:
stub types in `Features/{Chapter}/{Slice}.cs` and an `EventModelDefinition` per chapter. It reaches critterstack the next
time the application pushes its model. See [Importing a board](#importing-a-board) for the command, and for
`critterstack model import`, which runs the import, the specs and the scaffold in one go.

**From a spec run**: a Bobcat run publishes its spec assembly's half of the model to every address
in `BOBCAT_MONITOR_URL`, under a source named for the assembly. Like the run itself, this never
slows or fails the suite. With the variable unset that is 5525, so the half reaches critterstack.

### The halves, and a stale one

Each producer pushes its own **half** of the model, and every half naming the same model is merged into one
canvas. A half stays until its producer pushes it again, so an old build's half (a renamed spec assembly, a host
export from last month) can keep merging into today's model.

**N halves** on the canvas lists them: the source, the model it names, when it was last pushed, from where, and how
many slices it carries. A half not pushed for a week while another half of the same model was is flagged, and a
banner names it. The threshold is `CritterStack:EventModelStaleAfterDays` (default 7).

A half is also flagged when it was pushed from **another repository or checkout** than the newest half: an old
clone, or a worktree nobody builds any more. That needs the producer to say where it pushed from, with the
optional `root`, `repository` and `branch` query parameters on the push
(`PUT /api/event-model/{source}?root=/code/wallets&branch=main`). critterstack works out the repository from the
checkout's git remote when only `root` is sent. A half whose push names none of them is never judged this way.

A flagged half is **still merged**. A host export is often pushed far less often than the spec halves and is
still the most authoritative half there is, so dropping a half is never automatic. **Remove** takes one out
(`DELETE /api/event-model/{source}?name={model}`), and its producer's next push brings it back.

## Importing a board

<!-- JEREMY: why the import lives in critterstack. Draft: "The import writes code into a project, so it must not need
that project to compile; and what it writes is JasperFx.Events Event Model definitions, so it is Critter Stack
specific. It moved here from Bobcat (`bobcat import-event-model`), which keeps the library that reads and writes
the stubs, because `write-specs` reads those stubs too." -->

### `critterstack import-event-model`

```bash
critterstack import-event-model board.json --model MyApp --namespace MyApp --out ./src/MyApp
```

Reads a board export and writes C# into `--out`. The input is any of:

- an [eventmodelers.ai](https://eventmodelers.ai) export (a board backup or a `config.json`)
- an emlang model (YAML)
- a dcb.events Playground model (JSON)
- an ESDM document, or a directory of `*.esdm.yaml` documents read as one model

| Flag | |
|---|---|
| `-m`, `--model <name>` | Model name. Defaults to the file name. It must be the application's Wolverine service name, or the imported model and the running application show as two models. |
| `-n`, `--namespace <ns>` | Namespace of the stubs and definitions. Defaults to the model name. |
| `-o`, `--out <dir>` | Directory written to, normally the application project. Defaults to the input's directory. Created when missing. |
| `--chapter <A> <B>` | Import only these chapters. The rest of the board is still read. |
| `--aggregate <Slice=Type>…` | The aggregate a slice decides against, over the inferred one. |
| `--starts-stream <Slice=Type>…` | The aggregate whose stream a slice starts, over the inference. |
| `--strong-typed-ids` | A `readonly record struct {Aggregate}Id(Guid Value)` per aggregate, in `Identities.cs`, used for every identity member and `IdentifiedBy`. |
| `--single-definition` | One `EventModelDefinition` for the whole model instead of one per chapter. |
| `-f`, `--force` | Overwrite existing files. Without it an existing file is merged into: new slices and types are added and nothing already there changes. |
| `--json` | Write the import to stdout as JSON (below) instead of the text report. |
| `-u`, `--url <url>` | Push the assembled model to a console, such as critterstack's own `http://localhost:5525`. |

The exit code is 0 when the import wrote its files (and the push, with `--url`, was taken), and 1 otherwise: a missing
file, a file of no known shape, a curated `.emodel.yaml` (no longer read), a malformed `--aggregate` or
`--starts-stream`, a `--chapter` the board does not have, or a push the console refused.

The flags, their short forms and the `--json` body are the ones `bobcat import-event-model` had, so a script that ran
the Bobcat command runs this one with the verb changed. `bobcat import-event-model` keeps working for now; the
next Bobcat release names this command when it runs, and the one after removes it.

**Review what it wrote before editing it.** Every inferred aggregate and stream start is reported with a ⚠ line, and
corrected with a one-line edit in the generated `{Chapter}Model.cs` or with the override flag the line names, never by
a re-import.

#### `--json`

```json
{
  "model": "Shop",
  "callouts": [
    {
      "slice": "PlaceOrder",
      "code": "stream-start-unknown",
      "aggregates": ["Order"],
      "message": "⚠ no example says whether it starts the Order stream, so it is assumed to append to one.",
      "evidence": { "events": ["OrderPlaced"], "examples": [] },
      "override": "--starts-stream PlaceOrder=Order"
    }
  ],
  "report": ["chapter 'Ordering': Command slice 'PlaceOrder'.", "…"],
  "files": [{ "path": "/src/Shop/Features/Ordering/PlaceOrder.cs", "mode": "write" }]
}
```

Each callout's `code` is stable. `override` is the flag that settles it; a project or merge callout carries `file`,
`fix`, `type`, `field` or `roles` instead. A file's `mode` is `write`, `merge` (an existing file the import added to)
or `kept` (an existing file with nothing to add). Pipe it to `critterstack warnings push` to keep the callouts in view
([below](#what-the-tools-could-not-decide)).

### `critterstack model import`

```bash
critterstack model import board.json --project ./src/MyApp --model MyApp --store marten
```

Runs three steps, in order, and stops at the first that fails:

1. the import, as `critterstack import-event-model`, into the project's directory (or `--out`)
2. `dotnet run --project <project> -- write-specs <board> …`: the application's own command, from
   `WolverineFx.Bobcat.EventModel`, which writes a spec per board example and the spec project
3. `dotnet run --project <project> -- scaffold`: the application's own command, which writes the handlers the model
   declares and the code lacks

Steps 2 and 3 run as child processes in the application, so the application must reference
`WolverineFx.Bobcat.EventModel` and end `Program.cs` with `return await app.RunJasperFxCommands(args);`.
critterstack runs nothing else: it starts no agent session and claims nothing.

It takes every flag `import-event-model` takes, and hands `write-specs` the ones given (`--model`, `--namespace`,
`--out`, `--chapter`, `--aggregate`, `--starts-stream`, `--strong-typed-ids`, `--single-definition`, `--force`), since
`write-specs` re-reads the board and must place each example the same way. Its own:

| Flag | |
|---|---|
| `-p`, `--project <app>` | The application project, a directory or its `.csproj`. Required. |
| `--store <marten\|polecat\|fisher>` | Handed to `write-specs`: how the spec project's test host runs the async daemon. |
| `--acts <board\|http\|message>` | Handed to `write-specs`: how a command example's act is written. |
| `--dry-run` | Print the three commands, and run none of them. |
| `--json` | Hand `--json` to each step and write one JSON object (below) instead of their text. |

The exit code is 0 when all three steps passed. Otherwise it is the failing step's own: 1 for the import, and
whatever `dotnet run` returned for `write-specs` or `scaffold`. Without `--json` each step's output goes to the terminal
as it runs, under a `==> 2/3 …` line naming the command.

With `--json`:

```json
{
  "exitCode": 0,
  "failedStep": null,
  "steps": [
    { "step": "import", "command": "critterstack import-event-model …", "exitCode": 0, "output": { "model": "MyApp", "callouts": [] } },
    { "step": "write-specs", "command": "dotnet run --project ./src/MyApp -- write-specs … --json", "exitCode": 0, "output": { } },
    { "step": "scaffold", "command": "dotnet run --project ./src/MyApp -- scaffold --json", "exitCode": 0, "output": { } }
  ]
}
```

A step's `output` is its own `--json` body when it wrote one, else its text; `error` is what it wrote to stderr.
`failedStep` names the step that stopped the loop. `--dry-run --json` writes `{ "dryRun": true, "steps": [...] }` with
each step's `command`.

<!-- JEREMY: what comes after the loop, if you want it said here. Draft: "Then build the spec project, see every spec
red, and implement slice by slice; the critterstack-sdd-* skills walk through it." -->

## What the canvas draws

critterstack, `bobcat ui` and CritterWatch draw the model with the same renderer, so one model looks the same
in each.

- **Lanes** for the Event Modeling grammar: triggers, commands, handlers, aggregates, events,
  projections, read models, external systems.
- **Edges within a slice**, drawn from each element's role: Trigger→Command→Handler→
  {Aggregate, Event, Message}, Event→Projection→ReadModel, ReadModel→Trigger for a pure view slice.
- **Chapter bands** above the lanes, one per contiguous run of same-chapter slices. The canvas
  never reorders slices, so an interleaved chapter draws one band per run with the same name.
- **Hotspots** — a pending specification, or a `SourceDisagreement` where two producers claim the
  same slice differently. A View slice whose scenarios between them arrange fewer events than the
  projection applies is a disagreement, and the right reading is that the view is under-specified.
- **Slice colouring from run evidence**, by spec identity, with a drill-down drawer showing each
  bound spec's step results and flagging touched types the model does not declare.

## What the tools could not decide

`wolverine scaffold` and `critterstack import-event-model` each report what they could not decide on their own: a stream
start inferred from a chapter that was not imported, an aggregate a command decides against with no `{Aggregate}Id`
member, `Apply` methods to add by hand, an application with no public `Program`. Both write those as JSON with
`--json`, and critterstack lists them beside the canvas so you can work through them:

```bash
wolverine scaffold --json | critterstack warnings push
```

```bash
critterstack import-event-model board.json --out ./src/MyApp --json | critterstack warnings push
```

`critterstack warnings push` prints each warning as text (the `--json` flag took the tool's own report off the terminal) and
sends the report to critterstack. `--source <name>` keeps two applications' reports apart, and `--url` names another critterstack;
`curl -X PUT --data-binary @- http://localhost:5525/api/event-model-warnings` does the same without the text.

On the canvas, **⚠ n warnings** opens them grouped by slice, each with its code, the flag or line that settles it (a
`--starts-stream` override, `public partial class Program;`), the file, and the evidence it was drawn from. A slice's
drill-down shows its own, and a plan's slice card carries a ⚠ badge linking to it.

- **Fixing clears it.** Each push replaces that tool's last report, so fix the warning and run the tool again: what
  it no longer reports is gone. Only what asks something of a person is listed; a file written, or what a re-import
  added, is not.
- **Dismiss** one you checked and judged fine, with why. It stays listed as dismissed while the tool still reports it,
  and the dismissal goes when the warning does, so a warning that returns later is not hidden.

The server never runs either tool: a person runs them, or `critterstack model import` does when a person types it.

## Identity

A specification's identity is `{Feature}/{Scenario}`, the same string a Bobcat run reports for it.
So the model's bound specs and the run evidence join with **no mapping table** to maintain. A
slice node in a plan names its specs by the same identities.

## See also

- [Runs and evidence](/guide/run-board) — where the evidence comes from
- `slice_coverage` in the [MCP tool reference](/reference/mcp-tools#runs)
