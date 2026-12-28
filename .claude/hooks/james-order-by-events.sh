#!/usr/bin/env bash
# Pre-James MVP: when a wait is written into a test, the pattern "Order is shown by events, not by time" comes with it.
# Knowing it was not enough: it was in memory and did not come up while the test was written. Runs before Edit and Write;
# the edit goes on as it is. An edit made by a shell command is not seen here: tools/check-test-waits.cs is for those.
input=$(cat)
file=$(jq -r '.tool_input.file_path // ""' <<<"$input")
[[ "$file" =~ /tests/.*\.cs$ ]] || exit 0
jq -r '.tool_input.new_string // .tool_input.content // ""' <<<"$input" \
  | grep -qE 'Thread\.Sleep|Task\.Delay|SpinUntil|\.Wait\(|WaitOne\(|WaitAsync\(|WaitForExit\(|CancelAfter\(|\.Elapsed|TickCount64' || exit 0
jq -n --arg pattern "$(cat <<'EOT'
[pre-James] You are writing a wait into a test. Order is shown by events, not by time.
- Ask what the time stands for: an order, something that must not happen, a hang, or the time itself?
- Order: let the program say what has happened, or hold it until it is told. Never "it has happened by now".
- Must not happen: let a later known event come, and check that nothing came before it.
- A limit only ever means "no answer". Never lengthen a wait to turn a test green.
- Check it: delay each side on purpose; the result must stay the same. Then look for the same fault elsewhere.
- A fixed sleep that remains needs its reason in a comment: tools/check-test-waits.cs lists them.
The whole pattern, in Mercury: <https://sky-omega.dev/ck/lesson-order-by-events-not-time>
EOT
)" '{hookSpecificOutput: {hookEventName: "PreToolUse", additionalContext: $pattern}}'
