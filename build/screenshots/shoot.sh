#!/usr/bin/env bash
# Retakes the docs' screenshots (build/screenshots/README.md): builds the server as it ships, starts it on an ephemeral
# port with every data path in a throwaway folder, seeds the demo (seed.mjs), captures the pages (capture.mjs) into
# docs/guide/images, then stops the server and deletes the folder. It never reads or writes ~/.critterstack, ~/.claude
# or ~/.bobcat, and never talks to a critterstack on 5525.
#
#   build/screenshots/shoot.sh                 everything
#   SHOTS_KEEP=1 build/screenshots/shoot.sh    leave the server up and the folder in place, to look around
#
# GITHUB_TOKEN (or a signed-in gh) lets the server read the demo plans' public issues; without one every issue card
# reads "GitHub cannot be read". CRITTERCRUSH_BOARD names the K9CRUSH board export the Event Model is seeded from,
# defaulting to a CritterStackSamples checkout beside this one.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
work="${SHOTS_WORK:-$(mktemp -d "${TMPDIR:-/tmp}/critterstack-shots.XXXXXX")}"
out="${SHOTS_OUT:-$repo/docs/guide/images}"
export CRITTERCRUSH_BOARD="${CRITTERCRUSH_BOARD:-$repo/../CritterStackSamples/CritterCrush/models/K9CRUSH.emlang.v3.2026-07-31.yaml}"

case "$(cd "$(dirname "$work")" && pwd)/$(basename "$work")" in
  "$HOME/.critterstack"*|"$HOME/.claude"*|"$HOME/.bobcat"*) echo "SHOTS_WORK must be a throwaway folder" >&2; exit 2 ;;
esac

port="$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')"
case "$port" in 5525|5526|5527) echo "refusing port $port" >&2; exit 2 ;; esac
url="http://127.0.0.1:$port"
run="$work/run"

server_pid=""
cleanup() {
  if [[ "${SHOTS_KEEP:-0}" == "1" ]]; then
    echo "left running: $url (pid $server_pid), data in $work"
    return
  fi
  [[ -n "$server_pid" ]] && kill "$server_pid" 2>/dev/null || true
  [[ -n "$server_pid" ]] && wait "$server_pid" 2>/dev/null || true
  rm -rf "$work"
}
trap cleanup EXIT

echo "working in $work"

# The server as it ships: Release, the SPA embedded.
(cd "$repo/src/CritterStack.FrontEnd" && { [[ -d node_modules ]] || npm ci; } && npm run build)
dotnet build "$repo/src/CritterStack/" -c Release -f net11.0 -p:EmbedFrontend=true -p:SkipFrontendBuild=true -o "$work/server" -v q -nologo
(cd "$here" && { [[ -d node_modules ]] || npm ci; } && npx playwright install chromium)

token="${GITHUB_TOKEN:-${GH_TOKEN:-$(gh auth token 2>/dev/null || true)}}"
[[ -n "$token" ]] || echo "no GitHub token: the issue cards will read that GitHub cannot be read" >&2

# Every path the server, the CLI and the run console write is under $run, and HOME with them.
data_env=(
  HOME="$run/home"
  CritterStack__Home="$run/home"
  CritterStack__DataPath="$run/coordination"
  CritterStack__PurgedPath="$run/purged"
  CritterStack__IconsPath="$run/icons"
  CritterStack__ClaudeConfigPath="$run/claude"
  CLAUDE_CONFIG_DIR="$run/claude"
  CritterStack__GitHubTokenFromGh=false
  Monitor__DataPath="$run/monitor"
  BOBCAT_MONITOR_DATA="$run/monitor"
)
mkdir -p "$run/home"

env -i PATH="$PATH" TMPDIR="${TMPDIR:-/tmp}" DOTNET_ROOT="${DOTNET_ROOT:-}" "${data_env[@]}" \
  ${token:+GITHUB_TOKEN="$token"} \
  ASPNETCORE_URLS="$url" \
  Logging__LogLevel__Default=Warning \
  dotnet "$work/server/CritterStack.dll" > "$work/server.log" 2>&1 &
server_pid=$!
echo "server $server_pid on $url"
until curl -sf "$url/api/about" > /dev/null; do
  kill -0 "$server_pid" 2>/dev/null || { echo "server exited" >&2; cat "$work/server.log" >&2; exit 1; }
  sleep 0.5
done

env "${data_env[@]}" node "$here/seed.mjs" "$url" "$work" "$work/server/CritterStack.dll"

# The GitHub sweep reads the demo's issues on its own schedule; wait until every issue card has been read.
if [[ -n "$token" ]]; then
  for _ in $(seq 1 60); do
    unread=$(curl -sf "$url/api/plans/saga-insight/status" | python3 -c 'import json,sys
d=json.load(sys.stdin); print(sum(1 for n in d["nodes"] if n.get("status") in (None, "unknown")))' || echo 1)
    [[ "$unread" == "0" ]] && break
    sleep 5
  done
fi

mkdir -p "$out"
node "$here/capture.mjs" "$url" "$out"
echo "screenshots in $out"
