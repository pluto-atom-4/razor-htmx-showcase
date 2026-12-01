#!/usr/bin/env bash
# Usage: SSE_COOKIE='factory.auth=<value>' scripts/check-sse.sh [base-url]; SSE_TIMEOUT is in seconds (default 10).
# Exit: 0 ping received, 1 no ping, 2 usage or setup error.
set -uo pipefail

base=${1:-http://localhost:8080}
base=${base%/}
timeout=${SSE_TIMEOUT:-10}

die() { echo "check-sse: $2" >&2; exit "$1"; }

[ -n "${SSE_COOKIE:-}" ] || die 2 "set SSE_COOKIE (see docs/deploy.md)"
case $SSE_COOKIE in
  *$'\n'* | *$'\r'*) die 2 "SSE_COOKIE must be one line" ;;
  factory.auth=?*) ;;
  *) die 2 "SSE_COOKIE must start with factory.auth=" ;;
esac
[[ $timeout =~ ^[1-9][0-9]*$ ]] || die 2 "SSE_TIMEOUT must be a positive whole number"
command -v curl >/dev/null || die 2 "curl not found"

body=$(mktemp) || die 2 "mktemp failed"
trap 'rm -f "$body"' EXIT

# Cookie goes through stdin to stay out of the process list; -q and --noproxy skip curlrc and proxies.
rc=0
status=$(printf 'Cookie: %s\n' "$SSE_COOKIE" |
  curl -q -s -N --noproxy '*' --max-time "$timeout" -H @- -H 'Accept: text/event-stream' \
    -o "$body" -w '%{http_code}' "$base/events") || rc=$?

# The stream never ends, so curl exit 28 (time limit) is the normal success path.
if [ "$status" = 200 ] && grep -qx 'event: ping' "$body"; then
  grep -m1 -A2 -x 'event: ping' "$body"
  echo "check-sse: ping received from $base/events (HTTP 200)"
  exit 0
fi
[ "$status" = 401 ] && die 1 "HTTP 401: cookie rejected or expired"
die 1 "no ping within ${timeout}s (HTTP $status, curl exit $rc)"
