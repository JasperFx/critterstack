# Measuring the server (critterstack#15)

A repeatable measurement of critterstack's memory and CPU at the scale a busy box reaches: a synthetic store, a server
started on it the way it ships, and three phases sampled the same way each time.

```bash
MEASURE_OUT=/tmp/critterstack-measure ./build/measure/measure.sh
```

It builds the test project and the server (Release, the SPA embedded), writes the store, starts the server, and runs
`startup`, `steady` and `burst`. Name phases to run only some: `./build/measure/measure.sh build store startup`. Each run
writes into `$MEASURE_OUT/${MEASURE_RESULTS:-results}`; the store and the server build are kept in `$MEASURE_OUT` and reused.

## What it never touches

- **No real data.** The server runs with `HOME` and every data path (`CritterStack__Home`, `DataPath`, `PlansPath`,
  `PurgedPath`, `IconsPath`, `ClaudeConfigPath`, the feed folder, `Monitor__DataPath`) inside `$MEASURE_OUT/run`, a copy of
  the store made fresh for each start and deleted at the end (`MEASURE_KEEP=1` keeps it). The script refuses an
  `$MEASURE_OUT` under `~/.critterstack`, `~/.stoat`, `~/.claude` or `~/.bobcat`.
- **No real ports.** It binds an ephemeral port on 127.0.0.1 and refuses 5525, 5526 and 5527; the burst publisher refuses
  them too. A live critterstack, Stoat or `bobcat ui` on the box is never asked anything.
- **No outbound traffic.** No GitHub token is configured (`GitHubTokenFromGh=false`), so the GitHub sweep stands down; the
  one feed the plans publish to is a local folder feed. Everything else (runs, sessions, the supervisor feed, the
  broadcaster) runs as it ships.
- **No starvation.** The burst is skipped when the box's 5-minute load average is over `MEASURE_MAX_LOAD` (default 12),
  lasts `MEASURE_BURST_SECONDS` (default 90, the publisher caps it at 180) and stops every process it started.

## The store

`src/Stoat.Tests/Measurement/` writes it through the server's own commands and recorder (explicit tests, so they build
with the suite and never run in it):

- 8 plans, 353 nodes: a release train of 200 across 8 repositories (issues, PRs, a gate with two steps, a publish, a
  consume, a review and a person's node each), an Event Model plan of 30 slices bound to spec identities, six side plans.
- 102 claims, each renewed 15 times; 3,600 GitHub observations (14 changes per issue or PR); feed, gate-run (10 attempts
  per gate) and session observations; 300 memories.
- The run archive of full gates: 66 test projects in 8 repositories on two frameworks (132 units), 7 gates each, so the
  board holds 5 per unit (660 runs, about 176,000 test results) and the rest are ejected. Most units are plain test
  projects (`test_started` / `test_finished`); about one in seven is a projected spec suite (planned steps, step results
  with cells, touched types). Folded by the same `BobcatPoller` sweep the server runs, so the `bobcat/runs` and
  `bobcat/specs` streams and documents are the server's own.

`CRITTERSTACK_MEASURE_RUN_SCALE` multiplies every unit's test count (default 1.0); `CRITTERSTACK_MEASURE_RUNS_PER_UNIT`
sets how many gates ran (default 7). The generator is seeded, so the same settings write the same shape.

## The phases

| Phase | What happens | What is kept |
|---|---|---|
| `startup` | The server starts on a fresh copy of the store; sampled for `MEASURE_STARTUP_SECONDS` (60) | `startup-*` |
| `steady` | Pollers sweep and the plan list and every plan's status are read every 30s (open pages, agents); `MEASURE_STEADY_SECONDS` (300), then a 60s trace | `steady-*` |
| `burst` | `MEASURE_GATES` (3) full gates publish at once, `MEASURE_PARALLEL` (6) units each, `MEASURE_RATE` (40) tests a second per unit, batched as Bobcat's publisher batches, traced throughout, then `MEASURE_COOL_SECONDS` (60) of cool-down | `burst-*` |

Each phase leaves:

- `*-samples.csv`: one line a second, physical footprint, resident size and CPU (100 = one core), read with
  `proc_pid_rusage`. **Physical footprint is the number to read**: on macOS resident size falls as a runaway is compressed
  and swapped.
- `*-counters.csv`: `dotnet-counters` System.Runtime, a line a second (heap by generation, committed, allocation rate, GC
  pauses, CPU).
- `*-footprint.txt` and `*-vmmap.txt`: the footprint by category, and the vmmap summary with the swapped (compressed) column.
- `*-gcdump.txt` and `*-heap.txt`: the live managed heap by type after a full GC, totalled by `gcdump_top.py` (the report
  prints per-object sizes) and split by owner.
- `*.speedscope.json` and `*-top.txt`: a `dotnet-trace` thread-time sample, summarised by `top_frames.py`: busy time charged
  to critterstack (`Stoat.*`), Bobcat, Wolverine, JasperFx / Fisher, ASP.NET, SQLite or the runtime, and the top frames.
- `steady-reads.csv`: how long each page read took; `burst-published.json`: what the burst posted and how long each post took.

`MEASURE_GC_SERVER=0` runs the server on workstation GC instead of Server GC (the Web SDK's default), to compare.

Needs macOS (`footprint`, `vmmap`, `proc_pid_rusage`) and the global tools `dotnet-counters`, `dotnet-gcdump` and
`dotnet-trace` (9.0 or later).
