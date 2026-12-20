# The Event Model

The system drawn as an [Event Model](https://eventmodeling.org) — slices on a timeline, grouped
into chapters, with the specifications bound to each one and the run evidence that says whether
they pass.

critterstack's **Event Model** page (<http://localhost:5525/event-model>) draws it, with the same renderer as
`bobcat ui` and CritterWatch, from the model pushed to critterstack's address, 5525, which is where every Bobcat producer
pushes by default. critterstack composes Bobcat's run console, so there is no second canvas to keep in step, and the page
adds what only critterstack has: the tools' [warnings](#what-the-tools-could-not-decide), the producers'
[halves](#the-halves-and-a-stale-one), and the slice a plan card's ⚠ badge opens.

![The Event Model page on four chapters of the public K9CRUSH board as CritterCrush imports them: the model picker, 2 halves, 36 warnings, the chapter filters, and the canvas's lanes with an inferred-aggregate hotspot](./images/event-model.png)

## Choosing a model

The console keeps every model pushed to it, and the page shows one. The **model** picker beside the title lists them by the
repository their halves came from, each with its slice count, its halves and when it was last pushed; the page opens on
the model pushed last, and `?model=` names one in a link. critterstack's own model is `critterstack`. The **run** picker beside it colours the canvas from one run's evidence, and lists
only runs of the model on screen: runs that ran a specification the model binds.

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
time the application pushes its model, or at once with `--url`, as a half of its own named `import`. See [Importing a board](#importing-a-board) for the command, and for
`critterstack model import`, which runs the import, the specs and the scaffold in one go.

**From a spec run**: a Bobcat run publishes its spec assembly's half of the model to every address
in `BOBCAT_MONITOR_URL`, under a source named for the assembly. Like the run itself, this never
slows or fails the suite. With the variable unset that is 5525, so the half reaches critterstack.

### The halves, and a stale one

![The halves drawer for CritterCrush: the board import's half and the host's export, each with its slice count, when and from which repository it was pushed, a remove button, and Forget CritterCrush](./images/event-model-halves.png)

Each producer pushes its own **half** of the model, and every half naming the same model is merged into one
canvas. A half stays until its producer pushes it again, so an old build's half (a renamed spec assembly, a host
export from last month) can keep merging into today's model.

**N halves** on the canvas lists the shown model's halves: the source, when it was last pushed, from where, and how
many slices it carries. A half not pushed for a week while another half of the same model was is flagged, and a
banner names it. The threshold is `CritterStack:EventModelStaleAfterDays` (default 7).

A half is also flagged when it was pushed from **another repository or checkout** than the newest half: an old
clone, or a worktree nobody builds any more. That needs the producer to say where it pushed from, with the
optional `root`, `repository` and `branch` query parameters on the push
(`PUT /api/event-model/{source}?root=/code/wallets&branch=main`). critterstack works out the repository from the
checkout's git remote when only `root` is sent. A half whose push names none of them is never judged this way. Two
Windows roots that differ only in case or in `\` against `/` (`C:\code\shop` and `c:/code/shop`) are one checkout, since
which spelling a producer sends depends on what started it; any other root is compared exactly, as POSIX paths are
case-sensitive. And a half is flagged when the checkout it was pushed from is **no longer on this machine**: a
temporary folder, a deleted worktree.

A half is replaced only by its own producer's next push, and the application's own export is the source `default`. A board
import pushed with `--url` is its own source, `import` (`--source` renames it), so it sits beside the application's half
the way a spec run's half does, and the canvas shows the union. A slice both halves carry is one slice, with the facts
of each, and a re-import replaces only the import's half.

A flagged half is **still merged**. A host export is often pushed far less often than the spec halves and is
still the most authoritative half there is, so dropping a half is never automatic. **Remove** takes one out
(`DELETE /api/event-model/{source}?name={model}`), and its producer's next push brings it back. **Forget** takes out a whole
model, every half of it, for a model nothing pushes any more, such as a sample a test suite pushed.

An empty stream lane still takes a full band on the canvas: the renderer draws it, and a thinner empty lane is the
renderer's to do.

## Importing a board

The import writes code into a project, so it must not need
that project to compile; and what it writes is JasperFx.Events Event Model definitions, so it is Critter Stack
specific. It moved here from Bobcat (`bobcat import-event-model`), which keeps the library that reads and writes
the stubs, because `write-specs` reads those stubs too.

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
| `-u`, `--url <url>` | Push the assembled model to a console, such as critterstack's own `http://localhost:5525`, as the half named by `--source`. |
| `--source <name>` | With `--url`: the source the model is pushed under. `import` when left out. See below. |

**What `--url` replaces.** A console keeps one half per source and model, and `PUT /api/event-model/{source}` replaces only
that one. The application's own `event-model --url` export is the source `default`, so an import pushed under that name
would replace the application's whole half with the board's chapters. The import therefore pushes under `import`, and
`--source <name>` picks another, for two boards of one model that should stay apart. Importing the same board again
replaces the `import` half and nothing else; two models imported with no `--source` each keep their own `import` half. The
name is fixed rather than made from the file's name so that a board exported again under a new name replaces the old half
instead of leaving its slices in the model. A model that is only imported and never exported by the application is
the `import` half alone.

The exit code is 0 when the import wrote its files (and the push, with `--url`, was taken), and 1 otherwise: a missing
file, a file of no known shape, a curated `.emodel.yaml` (no longer read), a malformed `--aggregate` or
`--starts-stream`, a `--chapter` the board does not have, or a push the console refused.

The flags, their short forms and the `--json` body are the ones `bobcat import-event-model` had, so a script that ran
the Bobcat command runs this one with the verb changed. <!-- Jeremy to review -->Since Bobcat 1.2.5,
`bobcat import-event-model` still runs, then says it has moved to this command and prints the `critterstack` command
line that does the same import; a later Bobcat release removes it.<!-- /Jeremy to review -->

**Review what it wrote before editing it.** Every inferred aggregate and stream start is reported with a ⚠ line, and
corrected with a one-line edit in the generated `{Chapter}Model.cs` or with the override flag the line names, never by
a re-import.

<!-- Jeremy to review -->
#### A board in the domain's language

A board is often drawn in the words the business uses, and the code in other words. Where the code already says what it
calls a thing, with `[EventModelLabel]`, the import uses the code's name for it rather than inventing one from the card's
title:

```csharp
[EventModelLabel("Place Order")]
public record SubmitOrder(Guid OrderId, [property: EventModelLabel("total")] decimal Amount);

public enum OrderStatus { [EventModelLabel("Open")] Pending, [EventModelLabel("Shipped")] Dispatched }
```

Before it names anything, the import reads the `[EventModelLabel]`s of the C# already under `--out` (skipping `bin`, `obj`
and dot folders). A card titled "Place Order" then becomes `SubmitOrder` in the definitions, and no `PlaceOrder` stub is
written. The same goes for a field titled "total" on that command, and for a value written on the board that is a labelled
enum member. This works for all four inputs: an eventmodelers.ai export, an emlang model, a dcb.events Playground model
and ESDM documents. A label matches a title by its letters, whatever the spacing and case, so `"Register tool"` matches the
title `RegisterTool`.

Two callouts report what the labels could not settle. Each one is a ⚠ line in the report, an entry in `--json`, and a
warning when piped to `critterstack warnings push`:

- `title-matches-no-label`: the code labels things, but nothing with this title. The name comes from the title, as before.
  If the type or field already exists under another name, label it and import again.
- `title-label-ambiguous`: more than one type (or field) carries this label, so the import cannot pick one. The name comes
  from the title. Give the labels distinct words.

<!-- Jeremy to review -->After either callout, the import has already written a stub (or a field) named after the title, and importing again only adds:
once you label the type or field (or make its label distinct) and import again, the code's name is used, but the title's stub
stays until you delete it.<!-- /Jeremy to review -->

A callout about a field names the type in `type` and the field in `field`, and each field is its own warning. Code that
carries no `[EventModelLabel]` at all imports exactly as it did before.
<!-- /Jeremy to review -->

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

It takes every flag `import-event-model` takes (`--url` and `--source` push the import's half, as above; `write-specs` is
told neither), and hands `write-specs` the ones given (`--model`, `--namespace`,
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

Then build the spec project, see every spec
red, and implement slice by slice; the `critterstack-sdd-*` skills walk through it.

## A plan from the model

Once the board is imported and the
specs are written, the model already says what the work is: each slice is a piece to build, and its specs say when it
is built. `critterstack model plan` turns that into a plan agents work through, so nobody writes the plan by hand and
the plan follows the board as it changes.

```bash
critterstack model plan
```

Asks the critterstack server to make a plan from the merged Event Model it holds (the model pushed last, or the one
`--model` names), or to update the plan made from it before. Nothing is built or run: the server reads the model it
already received. The plan is an ordinary plan, imported the way `import_plan` imports one, and a person or a
supervising agent works it. critterstack claims nothing and starts nothing.

| The model has | The plan gets |
|---|---|
| A slice someone declared, or one with a bound specification | A `slice` node: the slice's name as `slice`, its `pattern`, its module as `domain`, and the `{Feature}/{Scenario}` identities of the specifications bound to it as `specs`. The id is the slice name in kebab case (`SwipeOnDog` → `swipe-on-dog`). |
| A slice only the code derives, with no bound specification | No node, unless `--include-derived` asks: see [Slices only the code derives](#slices-only-the-code-derives). |
| A module, or a chapter | A `test-run-gate` node, `gate-{name}`, depending on that module's or chapter's slices. |
| The model as a whole | A `review` node, `review`, depending on every gate: the review of the integration branch before its pull request. |

The plan's slug is the model's name in kebab case, its title says which model, and its integration branch (`branch:`)
is the slug, unless `--slug`, `--title` or `--branch` say otherwise.

### Edges

| Slice pattern | Depends on |
|---|---|
| `command` | No slice. |
| `view` | The slices emitting an event the view reads. |
| `automation` | The slices emitting the event (or publishing the message) that triggers it. A board's automation names its trigger only as a label (`Dog Liked`), which is matched to an event's name. |
| `query` | The views projecting the read model it reads. |
| `translation` | No slice: it sits at the edge, even when it reads an event a slice emits. |

An edge that would close a cycle (two automations, each triggered by what the other emits) is left out, and the run
says which. Link the two by hand if the work should go that way.

### Slices only the code derives

The application's half of the model
describes everything the code does, including routes and projections nobody drew on the board. Those are real, but no
specification will ever be written for them, so a node for one could never be done, and neither could the gate and the
review that wait on it.

By default the plan leaves out a slice that only a producer derived from code, with no claim from a declaration (the
board import, an `EventModelDefinition`, a spec's binding), and that binds no specification. In a Wolverine and Marten
application these are typically:

- a `GET` endpoint's route (pattern `query`, no chapter);
- an inline snapshot aggregate (pattern `view`), which can carry the chapter of the code it sits in;
- a message that crosses chapters with no pattern of its own.

Such a slice gets no node, and no gate depends on it. Every slice someone declared stays, with or without specs, and so
does a derived slice that has at least one specification bound to it. The run lists what it left out:

```text
  left out 3 slice(s) only derived from code that bind no specification (--include-derived makes nodes for them):
    · GET /api/shifts/{id}
    · Shift
    · DogPlacedInFoster
```

`--json` carries the same names as `leftOut`. `--include-derived` (`includeDerived` over REST and MCP) makes a node for
every slice, as `model plan` did before critterstack#23; those nodes read `unrealized`, and their gates wait on them.

### Gates

`--gates auto` (the default) gives one gate per module when every slice names a module, else one per chapter (a slice
naming none is in a gate named for the model), else one gate for the whole model. `--gates module` and
`--gates chapter` choose. A slice left out (above) is in no gate, and a module or chapter whose slices are all left out gets no gate. A gate names the application's repository (`repo:`) when `--repo` gives it, or
when every half of the model was pushed from the same one.

#### Each gate's test step

When you run the specs with critterstack listening, the spec run pushes its own half of the model, named for the spec
assembly (`CritterCrush.Specs` pushes as `CritterCrush-Specs`) and stamped with the checkout it ran in. From that half,
`model plan` finds the spec project in the checkout on this machine and gives each chapter gate a `specs` step that runs
just that chapter's specs, in the namespace `write-specs` puts them in (`{spec project}.{chapter}`, the chapter's name
as an identifier):

```yaml
- id: gate-booking-appointments
  kind: test-run-gate
  title: 'Booking Appointments chapter: every spec green'
  repo: JasperFx/CritterStackSamples
  steps:
    - id: specs
      title: the Booking Appointments specs in CritterCrush.Specs
      run: dotnet test --project CritterCrush.Specs --filter-namespace CritterCrush.Specs.BookingAppointments
```

The project path is relative to the checkout's root, which is where `critterstack gate run` runs a step, and the
gate's `repo:` is the repository the half was pushed from, so `gate run` refuses to run it from any other checkout.
Whoever works the gate runs `critterstack gate run {plan}/{gate}`, and the gate's brief says so.

A gate gets no step, and keeps the brief that says to run the spec project through
`critterstack gate exec {plan}/{gate}`, when:

- no spec run's half of the model names a spec project in a checkout on this machine (the specs never ran with
  critterstack listening, or ran on another machine);
- the gates are per module: specs are laid out by chapter, so no filter picks out one module's specs
  (`--gates chapter` makes the steps);
- its slices name no chapter (the gate named for the model, beside chapter gates);
- the spec project declares no namespace for its chapter, or is not an xUnit project, whose `--filter-namespace` the
  step uses. A plan with one gate for the whole model runs each spec project whole, whatever its framework.

The run lists each such gate, and why, so you can declare its command:

```text
  1 gate(s) need a step, the test command that proves them, declared by hand:
    · gate-critter-crush: its slices name no chapter, so no namespace holds just their specs; declare the test command
```

`--json` carries the same list as `needsStep`, each with its `id` and `why`. Two spec projects that both hold a
chapter's specs give its gate a step each, named for the project.

### Running it again

Run it again after the board changes and the plan is diffed the way `import_plan` diffs a document: a model that has
not changed records nothing.

- A slice new on the board adds its node, and its gate takes it.
- A slice gone from the board takes its node out, **unless someone worked on it**: claimed it (released or lapsed
  claims included, with their reports and steps), ran its gate, or submitted a review on it, or a node another plan
  owns depends on it. Then it stays, and the run says why. A node you added that depends on it keeps it too.
- A slice only the code derives is treated the same way: on a plan made with it, a run without `--include-derived`
  takes its node out unless someone worked on it. A node that stays for that reason is in no gate any more.
- The edges between the model's own nodes (slices, gates, the review) are the model's, so a re-run adds and takes
  them away. Edges to anything else, such as a `pr` node you added after the review, are kept.
- What the model has no word on is kept on its nodes: a brief, a gate's steps, `uses`,
  `assignee`, `exclusive`, `reverify`. A gate with no steps takes the step the spec run's half gives it; a gate
  with steps keeps them, so a step you edited or declared is never replaced.
- The plan keeps its title and branch unless `--title` or `--branch` give new ones, and keeps every other header field.

It refuses, and changes nothing, when a node of another kind already holds an id the model derives, or when a plan of
that slug shares no slice with the model and would lose nodes to it: name another plan with `--slug`.

### Flags

| Flag | |
|---|---|
| `[<model.json>]` | A model file, the JSON `GET /api/event-model` serves, sent in place of the one the server holds. |
| `-m`, `--model <name>` | Which model the server holds; the one pushed last when left out. |
| `--slug <slug>` | The plan's slug. |
| `--title <title>` | The plan's title. |
| `--branch <branch>` | The plan's integration branch. |
| `--gates <auto\|module\|chapter>` | What each gate covers. |
| `--repo <owner/name>` | The application's repository, written on each gate. |
| `--by <name>` | Who is making the plan; your user name when left out. |
| `--include-derived` | Make a node for every slice, including those only derived from code that bind no specification. |
| `--dry-run` | Print what would change and the plan's YAML, and import nothing. With a model file and no server answering, it derives the plan here as a new one and says it was not compared with a stored plan. |
| `--json` | Write the server's answer as JSON. |
| `-u`, `--url <url>` | The critterstack server; `CRITTERSTACK_URL`, else `http://localhost:5525`. |

```text
plan 'k9crush' from model 'K9crush', a gate per chapter
  + audit-swipes
  ~ match-list
  ~ gate-the-swiper
  = detect-mutual-match: claimed by worker-1, so it stays though the model no longer derives it
  note: slice 'AuditSwipes' has no bound specification, so its node reads unrealized until write-specs' specs reach the model
  recorded 4 event(s)
```

`+` is a node added, `~` a node changed, `-` a node taken out, `=` a node kept, with why. The exit code is 0, or 1 when
nothing was imported. The same is `POST /api/plans/from-model` over REST and `plan_from_model` over MCP.

Read the plan and point a lead agent at it: `next_ready_nodes` hands out the slices in the order the model allows.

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
- **Implementation or behaviour.** The canvas opens in the implementation view, everything the code does. **Hide
  implementation** in its toolbar switches to the behaviour view, the board a domain expert reads: screens, commands,
  events and read models, with no handlers, aggregates, messages or projections, and arrows drawn through them. The
  behaviour view goes into the URL as `?view=behaviour` with the rest of the viewport, so a link to it opens in it.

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

![The warnings drawer: what import-event-model could not decide, grouped by slice, each with its code, the evidence, the flag that settles it with a copy button, and dismiss](./images/event-model-warnings.png)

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
