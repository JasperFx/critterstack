#!/usr/bin/env bash
# critterstack#15: measure the server's memory and CPU on a synthetic store, in three phases (startup, steady state, a
# burst of runs). See build/measure/README.md. Everything it starts runs on an ephemeral port with every data path in
# $MEASURE_OUT, and is stopped before it exits; it never reads or writes ~/.critterstack, ~/.stoat or ~/.claude.
set -euo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
out="${MEASURE_OUT:-$(mktemp -d "${TMPDIR:-/tmp}/critterstack-measure.XXXXXX")}"
framework="${MEASURE_FRAMEWORK:-net10.0}"
startup_seconds="${MEASURE_STARTUP_SECONDS:-60}"
steady_seconds="${MEASURE_STEADY_SECONDS:-300}"
burst_seconds="${MEASURE_BURST_SECONDS:-90}"
cool_seconds="${MEASURE_COOL_SECONDS:-60}"
max_load="${MEASURE_MAX_LOAD:-12}"
phases="${*:-build store startup steady burst}"

case "$(cd "$(dirname "$out")" && pwd)/$(basename "$out")" in
  "$HOME/.critterstack"*|"$HOME/.stoat"*|"$HOME/.claude"*|"$HOME/.bobcat"*) echo "MEASURE_OUT must be a throwaway folder" >&2; exit 2 ;;
esac
results="$out/${MEASURE_RESULTS:-results}"
mkdir -p "$results"
echo "measuring into $out"

port="$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')"
case "$port" in 5525|5526|5527) echo "refusing port $port" >&2; exit 2 ;; esac
url="http://127.0.0.1:$port"

server_pid=""
counters_pid=""
cleanup() {
  [[ -n "$counters_pid" ]] && kill "$counters_pid" 2>/dev/null || true
  [[ -n "$server_pid" ]] && kill "$server_pid" 2>/dev/null || true
  [[ -n "$server_pid" ]] && wait "$server_pid" 2>/dev/null || true
  if [[ "${MEASURE_KEEP:-0}" != "1" ]]; then rm -rf "$out/run"; fi
}
trap cleanup EXIT

# --- phases ---

build() {
  [[ -f "$repo/src/Stoat.FrontEnd/dist/index.html" ]] || (cd "$repo/src/Stoat.FrontEnd" && npm run build)
  dotnet build "$repo/src/Stoat.Tests/" -c Release -f "$framework" -v q -nologo
  # The server as it ships: Release, the SPA embedded.
  dotnet build "$repo/src/Stoat/" -c Release -f "$framework" -p:EmbedFrontend=true -p:SkipFrontendBuild=true -o "$out/server" -v q -nologo
}

store() {
  if [[ -f "$out/store/coordination/stoat.db" ]]; then echo "store exists: $out/store"; return; fi
  mkdir -p "$out/store"
  CRITTERSTACK_MEASURE_DIR="$out/store" dotnet test --project "$repo/src/Stoat.Tests/" -f "$framework" -c Release --no-build \
    --filter-method "*writes_the_synthetic_store" --explicit only > "$results/store.log" 2>&1
  cp "$out/store/store-summary.json" "$results/"
}

start_server() {
  rm -rf "$out/run" && cp -R "$out/store" "$out/run"
  local run="$out/run"
  env -i HOME="$run/home" PATH="$PATH" TMPDIR="${TMPDIR:-/tmp}" DOTNET_ROOT="${DOTNET_ROOT:-}" \
    ASPNETCORE_URLS="$url" \
    CritterStack__Home="$run/home" \
    CritterStack__DataPath="$run/coordination" \
    CritterStack__PlansPath="$run/plans" \
    CritterStack__PurgedPath="$run/purged" \
    CritterStack__IconsPath="$run/icons" \
    CritterStack__ClaudeConfigPath="$run/claude" \
    CLAUDE_CONFIG_DIR="$run/claude" \
    CritterStack__GitHubTokenFromGh=false \
    CritterStack__Feeds__measure__Path="$run/feed" \
    Monitor__DataPath="$run/monitor" \
    BOBCAT_MONITOR_DATA="$run/monitor" \
    Logging__LogLevel__Default=Warning \
    ${MEASURE_GC_SERVER:+DOTNET_gcServer=$MEASURE_GC_SERVER} \
    dotnet "$out/server/Stoat.dll" > "$results/server-$1.log" 2>&1 &
  server_pid=$!
  echo "server $server_pid on $url"
  local started
  started=$(python3 -c 'import time; print(time.time())')
  until curl -sf "$url/api/about" > /dev/null; do
    kill -0 "$server_pid" 2>/dev/null || { echo "server exited" >&2; cat "$results/server-$1.log" >&2; exit 1; }
    sleep 0.2
  done
  python3 -c "import time; print('answered after %.1fs' % (time.time() - $started))" | tee "$results/$1-answered.txt"
  dotnet-counters collect -p "$server_pid" --counters System.Runtime --format csv --refresh-interval 1 \
    -o "$results/$1-counters.csv" > /dev/null 2>&1 &
  counters_pid=$!
}

stop_server() {
  [[ -n "$counters_pid" ]] && kill "$counters_pid" 2>/dev/null || true
  counters_pid=""
  kill "$server_pid" 2>/dev/null || true
  wait "$server_pid" 2>/dev/null || true
  server_pid=""
}

# One line per second: elapsed, resident KB, %CPU over the interval (from cumulative CPU time), physical footprint.
sample() { # name seconds
  local name="$1" seconds="$2"
  python3 "$repo/build/measure/sample.py" "$server_pid" "$seconds" > "$results/$name-samples.csv"
}

snapshot() { # name: footprint, vmmap summary, then a gcdump (which forces a full GC, so it goes last)
  footprint -p "$server_pid" > "$results/$1-footprint.txt" 2>&1 || true
  vmmap --summary "$server_pid" > "$results/$1-vmmap.txt" 2>&1 || true
  dotnet-gcdump collect -p "$server_pid" -o "$results/$1.gcdump" > /dev/null 2>&1 || true
  dotnet-gcdump report "$results/$1.gcdump" > "$results/$1-gcdump.txt" 2>&1 || true
  python3 "$repo/build/measure/gcdump_top.py" "$results/$1-gcdump.txt" > "$results/$1-heap.txt" 2>&1 || true
}

page_reads() { # seconds: elapsed, route, milliseconds
  local until=$((SECONDS + $1)) slugs
  slugs=$(curl -sf "$url/api/plans" | python3 -c 'import json,sys; print(" ".join(p["slug"] for p in json.load(sys.stdin)))' || true)
  echo "seconds,route,ms"
  local start=$SECONDS
  while (( SECONDS < until )); do
    for route in /api/plans /api/plans/ready $(for s in $slugs; do echo "/api/plans/$s/status"; done); do
      echo "$((SECONDS - start)),$route,$(curl -s -o /dev/null -w '%{time_total}' "$url$route" | awk '{printf "%.0f", $1 * 1000}')"
    done
    sleep 30
  done
}

startup() {
  start_server startup
  sample startup "$startup_seconds"
  snapshot startup
}

steady() {
  [[ -n "$server_pid" ]] || start_server steady
  # What open pages and agents ask for: the plan list and every plan's status, every 30 seconds, timed.
  page_reads "$steady_seconds" > "$results/steady-reads.csv" &
  local reads_pid=$!
  sample steady "$steady_seconds"
  wait "$reads_pid" || true
  dotnet-trace collect -p "$server_pid" --profile dotnet-sampled-thread-time --format Speedscope --duration 00:00:01:00 -o "$results/steady.nettrace" > "$results/steady-trace.log" 2>&1 || true
  snapshot steady
}

burst() {
  [[ -n "$server_pid" ]] || start_server burst
  local load
  # vm.loadavg reads "{ 1m 5m 15m }", so the 5-minute average is the third field: the first is the brace.
  load=$(sysctl -n vm.loadavg | awk '{print $3}')
  if python3 -c "import sys; sys.exit(0 if $load > $max_load else 1)"; then
    echo "5-minute load average $load is over $max_load: the box is busy, so the burst is skipped (MEASURE_MAX_LOAD raises it)" | tee "$results/burst-skipped.txt"
    return
  fi
  echo "5-minute load average $load before the burst" > "$results/burst-load.txt"
  dotnet-trace collect -p "$server_pid" --profile dotnet-sampled-thread-time --format Speedscope --duration "00:00:$(printf '%02d' $((burst_seconds / 60))):$(printf '%02d' $((burst_seconds % 60)))" \
    -o "$results/burst.nettrace" > "$results/burst-trace.log" 2>&1 &
  local trace_pid=$!
  python3 "$repo/build/measure/sample.py" "$server_pid" $((burst_seconds + cool_seconds)) > "$results/burst-samples.csv" &
  local sample_pid=$!
  CRITTERSTACK_MEASURE_URL="$url" CRITTERSTACK_MEASURE_BURST_SECONDS="$burst_seconds" CRITTERSTACK_MEASURE_BURST_OUT="$results/burst-published.json" \
    dotnet test --project "$repo/src/Stoat.Tests/" -f "$framework" -c Release --no-build \
    --filter-method "*publishes_a_burst_of_runs" --explicit only > "$results/burst-publisher.log" 2>&1 || echo "the publisher reported failures (see burst-publisher.log)"
  footprint -p "$server_pid" > "$results/burst-end-footprint.txt" 2>&1 || true
  wait "$trace_pid" || true
  wait "$sample_pid" || true
  snapshot burst
}

for phase in $phases; do
  echo "== $phase"
  "$phase"
done

stop_server
for trace in "$results"/*.nettrace; do
  [[ -f "$trace" ]] || continue
  dotnet-trace convert --format speedscope -o "${trace%.nettrace}" "$trace" > /dev/null 2>&1 || true
  python3 "$repo/build/measure/top_frames.py" "${trace%.nettrace}.speedscope.json" > "${trace%.nettrace}-top.txt" || true
done
echo "results in $results"
