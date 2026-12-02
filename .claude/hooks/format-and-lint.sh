#!/usr/bin/env bash
#
# PostToolUse hook: format and lint the single file Claude just edited.
#
# Two deliberate design choices:
#
#   1. It always exits 0. PostToolUse hooks cannot block an action (exit code 2 only blocks
#      on events that support it, such as PreToolUse and Stop). A non-zero exit here just
#      produces noise. Linter output still reaches Claude as context, which is the point:
#      it sees its own mistakes immediately, in the same turn.
#
#   2. Every tool is guarded by `command -v`. Missing tools are skipped silently rather than
#      failing, so the same hook works across a polyglot machine without per-repo editing.
#
# Add languages by adding a case branch. Keep each branch fast — this runs after every edit.

set -uo pipefail

have() { command -v "$1" >/dev/null 2>&1; }

# The hook payload arrives on stdin as JSON; the edited path is tool_input.file_path.
# Tries python3, then python (the common name on Windows), then jq — guarded by have()
# like every language tool below, so a missing interpreter degrades to a no-op instead of
# silently skipping every file type via an unguarded dependency.
PYEXTRACT='import sys,json
try:
    d = json.load(sys.stdin)
    print(d.get("tool_input", {}).get("file_path", ""))
except Exception:
    print("")'

if have python3; then
    FILE=$(python3 -c "$PYEXTRACT" 2>/dev/null) || FILE=""
elif have python; then
    FILE=$(python -c "$PYEXTRACT" 2>/dev/null) || FILE=""
elif have jq; then
    FILE=$(jq -r '.tool_input.file_path // empty' 2>/dev/null) || FILE=""
else
    FILE=""
fi

[ -z "$FILE" ] && exit 0
[ -f "$FILE" ] || exit 0

case "$FILE" in
  *.py)
    have ruff && { ruff format -- "$FILE"; ruff check --fix -- "$FILE"; }
    ;;

  *.ts|*.tsx|*.js|*.jsx|*.mjs|*.cjs)
    have npx && {
      npx --no-install prettier --write -- "$FILE" 2>/dev/null
      npx --no-install eslint --fix -- "$FILE" 2>/dev/null
    }
    ;;

  *.rs)
    have rustfmt && rustfmt --edition 2021 -- "$FILE"
    # clippy is per-crate, not per-file, and too slow for a per-edit hook.
    # Run it from the Stop hook or your test command instead.
    ;;

  *.go)
    have gofmt && gofmt -w "$FILE"
    have goimports && goimports -w "$FILE"
    have go && go vet "./$(dirname "$FILE")/..." 2>&1 | head -20
    ;;

  *.cs)
    # dotnet format resolves the whole project, so it is slower than the rest.
    # If it drags, drop this branch and rely on .editorconfig severities surfacing in build.
    have dotnet && dotnet format --include "$FILE" --verbosity quiet 2>/dev/null
    ;;

  *.c|*.h|*.cc|*.cpp|*.hpp|*.hh|*.cxx)
    have clang-format && clang-format -i "$FILE"
    # Needs compile_commands.json in the project root to resolve includes.
    have clang-tidy && [ -f compile_commands.json ] && \
      clang-tidy --quiet "$FILE" 2>/dev/null | head -40
    ;;

  *.gd)
    have gdformat && gdformat "$FILE" 2>/dev/null
    have gdlint && gdlint "$FILE" 2>&1 | head -20
    ;;
esac

exit 0
