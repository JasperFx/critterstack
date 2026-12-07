# Reporting progress

A test run's progress is visible while it runs. A whole procedure is not: a push gate that runs frontend checks, fourteen gate
suites, a Docker reset and four heavy suites says nothing until it ends. The script knows its steps before it starts, so it
**declares them and reports through them**, and critterstack shows "PushGate 6/19 · EventStoreExplorerTests 37/120" on the
Agents page while it runs. An agent can do the same for its own work.

A progress describes. It never decides a node's status, a gate or a merge: a gate is still decided by its runs, and a node by
what GitHub, the feeds and Bobcat observe.

The same calls serve every reporter: the HTTP routes (the [progress wire contract](/reference/progress)), the
`critterstack progress` command for scripts, and the `*_progress` [MCP tools](/reference/mcp-tools#progress) for agents.

## From a shell script

```bash
#!/usr/bin/env bash
set -euo pipefail

# start prints the progress id; every later call reads it from CRITTERSTACK_PROGRESS.
export CRITTERSTACK_PROGRESS=$(critterstack progress start PushGate \
  --step frontend:"Frontend checks" --step suites:"Gate suites" --step docker:"Docker reset")

critterstack progress report --step frontend --state running
if npm run check; then
  critterstack progress report --step frontend --state done
else
  critterstack progress report --step frontend --state failed --exit-code $?
fi

# A suite run under a Bobcat run tag needs no reports: its step follows the run.
critterstack progress add --parent suites --step core:CoreTests --run-tag pushgate/core
BOBCAT_RUN_TAG=pushgate/core dotnet test --project src/CoreTests

critterstack progress report --message "Resetting Docker"
critterstack progress report --step docker --state running --done 0 --total 4 --unit containers
# …
critterstack progress finish
```

`start` sends `CLAUDE_CODE_SESSION_ID` when it is set, so the progress shows under the session that ran the script; `--plan`
and `--node` tie it to a node, so a plan filter on the event stream keeps it. The commands never fail the script: with no critterstack
answering, they say so on stderr and exit 0, and `start` still prints an id.

## From a build script

A Nuke target, or any build script, makes the same calls. Here over HTTP from C#, with no package to reference:

```csharp
using var http = new HttpClient { BaseAddress = new Uri("http://localhost:5525/") };
var id = $"pushgate-{Guid.NewGuid():N}"[..20];

await http.PostAsJsonAsync("api/progress", new
{
    name = "PushGate", id, session = Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID"),
    steps = Suites.Select(suite => new { id = suite.Name, title = suite.Name, runTag = $"pushgate/{suite.Name}" })
});

foreach (var suite in Suites)
{
    // Each suite publishes its run under its tag, so its step follows the run on its own.
    RunSuite(suite, runTag: $"pushgate/{suite.Name}");
}

await http.PostAsJsonAsync($"api/progress/{id}/finish", new { });
```

Wrap the calls so a critterstack that is not running never fails the build, as the command does.

## What shows it

- **The Agents page**: under each session, its open progress, a bar of done, running, failed and queued steps, and the
  running step's own count. A session's own page shows the same, and so does a node's zoom for a progress tied to the node.
  The node's card on the plan page carries one row of it while it runs: a short bar of its steps and the running step with its
  count.
- **The event stream**: `progress-started`, `progress-step` and `progress-finished`, and the ephemeral `progress-tick`, so a
  supervisor sees its workers' steps. See [Progress events](/reference/events#kinds-progress).
- **`get_progress`** and `GET /api/progress`, by session, plan and node, or repository.

A progress finished, or silent, for more than 7 days is removed (`CritterStack:ProgressRetentionDays`).

<!-- Jeremy to review -->
## Spoken updates

Several agents running `say` at once talk over one another. Instead, an agent reports with `speak: true` (`report_progress`,
the `report` route, or `critterstack progress report --speak`), and critterstack reads the reports out one at a time, each
after the agent's short name: `Kafka batch for: the Kafka suite passed`. <!-- Jeremy to review -->The short name is the first three
words of the progress's session's title, else the agent name declared for that session, else the progress's `by`, else its name.<!-- /Jeremy to review -->

The voice is **off by default**, and only a person at this machine switches it: the top bar's 🔇 / 🔊 (with **mute 1h** while
it is on), or

```bash
critterstack voice on
critterstack voice mute 30m     # an hour when no duration is given
critterstack voice unmute
critterstack voice off
critterstack voice status
```

No MCP tool switches it: an agent can ask to be spoken and never turn the voice on. Turned off or muted, what was waiting is
dropped, never read out later. A message that waited more than two minutes is dropped too, one repeated while it waits is said
once, a long one is cut, and each agent is heard at most once every 20 seconds
([the settings](/guide/configuration#spoken-updates)).

The voice is `say` on macOS and Windows' own on Windows. On Linux there is none until you name a command
(`CritterStack:Voice:Command`, e.g. `spd-say {text}`); until then the toggle says the machine has no voice.

### Events, the browser, a voice each, quiet hours

The **▾** beside the toggle (while the voice is on) has the rest:

- **Also say, with no agent asking**: events from the [event stream](/reference/events), each kind switched on or off,
  none by default: *a question for you*, *a gate, run or progress failed* (including a merge critterstack stopped),
  *CI finished on a pull request*, *a package published*. A question or a failure goes ahead of routine reports. The same
  list is `CritterStack:Voice:Events` (`question,failure,ci,published`) or `PUT /api/voice/events`.
- **Speak in this browser**: this page takes over the voice while it is open, on any operating system and with no
  command configured, and the machine stays quiet. A browser needs one click per page load before it may speak; that
  click is it. Several tabs agree among themselves which one speaks, and closing the page gives the voice back.
- **A voice per agent**: off by default. Name the voices in `CritterStack:Voice:Voices` (on macOS, `say -v '?'` lists
  them) and put `{voice}` in the command (`say -v {voice} {text}`); each agent always gets the same one, so they can be
  told apart by ear. The browser uses its own voice of the same name, else one of its own per agent.
- **Quiet hours**: `CritterStack:Voice:QuietHours`, such as `22:00-07:00` in this machine's time. Nothing is said then,
  and nothing waits to be said after.
<!-- /Jeremy to review -->

