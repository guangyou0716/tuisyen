#!/usr/bin/env bash
# Smoke test of a running Tuisyen server (normally the Docker Compose stack, see compose.yaml):
# health, anonymous sign-in page in EN and BM, wrong password refused, demo admin signs in,
# the seeded classes come back from the API, the timetable page renders (with ICU day names in BM),
# forwarded headers ignored unless a proxy is trusted (EXPECT_TRUSTED_PROXY=1: HSTS on forwarded HTTPS),
# and the signed-in session survives an app restart when RESTART_CMD is given.
# Usage: BASE=http://127.0.0.1:8080 DEMO_PASSWORD=... [EXPECT_TRUSTED_PROXY=1] [RESTART_CMD="docker compose up -d --force-recreate app"] tools/compose-smoke.sh
# Needs bash, curl and jq. Never prints the password.
set -euo pipefail

base="${BASE:-http://127.0.0.1:8080}"
base="${base%/}"
: "${DEMO_PASSWORD:?set DEMO_PASSWORD to the demo staff password}"
jar="$(mktemp)"
body="$(mktemp)"
trap 'rm -f "$jar" "$body"' EXIT
ok() { echo "ok  $*"; }
fail() { echo "FAIL $*" >&2; exit 1; }

wait_healthy() {
  for _ in $(seq 1 90); do
    if [ "$(curl -s -o "$body" -w '%{http_code}' "$base/health" || true)" = 200 ] && jq -e '.status == "ok"' "$body" >/dev/null 2>&1; then
      return 0
    fi
    sleep 2
  done
  fail "$base/health did not answer {\"status\":\"ok\"} within 180 s"
}

# GET with the cookie jar; prints the status code, body in $body.
get() { curl -s -b "$jar" -c "$jar" -o "$body" -w '%{http_code}' "$@"; }

wait_healthy
ok "GET /health -> 200 {\"status\":\"ok\"}"

[ "$(get -H 'Accept-Language: en' "$base/login")" = 200 ] || fail "GET /login is not 200"
grep -q 'Staff sign-in' "$body" || fail "/login has no 'Staff sign-in' heading"
ok "GET /login (EN) -> 200, 'Staff sign-in'"

[ "$(curl -s -o "$body" -w '%{http_code}' -H 'Accept-Language: ms-MY' "$base/login")" = 200 ] || fail "GET /login (BM) is not 200"
grep -q 'Log masuk kakitangan' "$body" || fail "/login in BM has no 'Log masuk kakitangan'"
ok "GET /login (Accept-Language ms-MY) -> 'Log masuk kakitangan'"

code="$(curl -s -o /dev/null -w '%{http_code}' "$base/api/classes")"
[ "$code" = 401 ] || fail "GET /api/classes without signing in gave $code, expected 401"
ok "GET /api/classes signed out -> 401"

csrf() { [ "$(get "$base/api/auth/csrf")" = 200 ] || fail "GET /api/auth/csrf"; jq -r .token "$body"; }
sign_in() { # $1 user, $2 password (from a variable, never echoed)
  local token payload
  token="$(csrf)"
  payload="$(jq -cn --arg u "$1" --arg p "$2" '{userName: $u, password: $p}')"
  curl -s -b "$jar" -c "$jar" -o "$body" -w '%{http_code}' -X POST "$base/api/auth/sign-in" \
    -H 'Content-Type: application/json' -H "X-CSRF-TOKEN: $token" --data-binary @- <<<"$payload"
}

code="$(sign_in admin "wrong-${RANDOM}-password")"
[ "$code" = 401 ] || fail "wrong password gave $code, expected 401"
ok "POST /api/auth/sign-in wrong password -> 401"

code="$(sign_in admin "$DEMO_PASSWORD")"
[ "$code" = 200 ] || fail "demo admin sign-in gave $code, expected 200"
jq -e '.user.userName == "admin" and .user.role == "Admin"' "$body" >/dev/null || fail "sign-in answer is not the admin"
ok "POST /api/auth/sign-in admin -> 200, role Admin"

[ "$(get "$base/api/classes")" = 200 ] || fail "GET /api/classes signed in is not 200"
classes="$(jq 'length' "$body")"
[ "$classes" -ge 1 ] || fail "no classes: the demo seed did not run"
ok "GET /api/classes signed in -> 200, $classes seeded classes"

[ "$(get -H 'Accept-Language: en' "$base/")" = 200 ] || fail "GET / signed in is not 200"
grep -q 'Timetable' "$body" || fail "timetable page has no 'Timetable'"
ok "GET / signed in (EN) -> 200, 'Timetable'"

[ "$(get -H 'Accept-Language: ms-MY' "$base/")" = 200 ] || fail "GET / signed in (BM) is not 200"
grep -q 'Jadual waktu' "$body" || fail "BM timetable has no 'Jadual waktu'"
grep -qE 'Isnin|Selasa|Rabu|Khamis|Jumaat|Sabtu|Ahad' "$body" || fail "BM timetable has no Malay day name (ICU culture data missing?)"
ok "GET / signed in (BM) -> 'Jadual waktu' with Malay day names (ICU present)"

# Forwarded headers: ignored unless the app was told which proxy to trust (TUISYEN_PROXY_NETWORK in compose).
# A forged "X-Forwarded-Proto: https" must not make the app send HSTS; from a trusted proxy it must.
hsts_lines="$(curl -s -o /dev/null -D - -H 'Host: tuisyen.example' -H 'X-Forwarded-Proto: https' "$base/health" | grep -ci '^strict-transport-security: max-age=' || true)"
if [ "${EXPECT_TRUSTED_PROXY:-0}" = 1 ]; then
  [ "$hsts_lines" = 1 ] || fail "from the trusted proxy network, X-Forwarded-Proto: https got no HSTS header"
  ok "trusted proxy: X-Forwarded-Proto https -> Strict-Transport-Security"
else
  [ "$hsts_lines" = 0 ] || fail "with no trusted proxy, a forged X-Forwarded-Proto: https got an HSTS header"
  ok "no trusted proxy: forged X-Forwarded-Proto https ignored (no HSTS)"
fi

if [ -n "${RESTART_CMD:-}" ]; then
  bash -c "$RESTART_CMD"
  wait_healthy
  [ "$(get "$base/api/auth/me")" = 200 ] || fail "after the restart the sign-in cookie no longer works (data-protection keys lost?)"
  jq -e '.userName == "admin"' "$body" >/dev/null || fail "/api/auth/me after restart is not the admin"
  ok "after '$RESTART_CMD': still signed in (GET /api/auth/me -> admin)"
  [ "$(get "$base/api/classes")" = 200 ] && [ "$(jq 'length' "$body")" = "$classes" ] || fail "classes changed after the restart"
  ok "after the restart: same $classes classes (data kept, seed not repeated)"
fi

echo "compose smoke test passed"
