#!/usr/bin/env bash
# Switches back to the release that was live before the last deploy (§14.3), then restarts the agent.
# Run as root on the VM: sudo /opt/breakpoint-agent/bin/rollback.sh
# Running it twice swaps back again (current and previous trade places).
set -euo pipefail

readonly AGENT_HOME=/opt/breakpoint-agent
readonly SERVICE=breakpoint-agent.service

die() { printf 'rollback: %s\n' "$*" >&2; exit 1; }

[[ $EUID -eq 0 ]] || die "run as root (sudo)"
current="$(readlink "$AGENT_HOME/current" 2>/dev/null)" || die "no current release"
previous="$(readlink "$AGENT_HOME/previous" 2>/dev/null)" || die "no previous release to roll back to"
[[ -d "$previous" ]] || die "previous release $previous no longer exists"
[[ "$previous" != "$current" ]] || die "previous and current are the same release ($current)"

if [[ -f /run/breakpoint-agent/state ]] && [[ "$(cat /run/breakpoint-agent/state)" == running* ]]; then
  # A rollback is usually urgent, so it does not wait; the run is stopped and reported as cancelled.
  printf 'rollback: warning: a run is active (%s); restarting stops it\n' "$(cat /run/breakpoint-agent/state)" >&2
fi

ln -sfn "$previous" "$AGENT_HOME/.current.tmp" && mv -T "$AGENT_HOME/.current.tmp" "$AGENT_HOME/current"
ln -sfn "$current" "$AGENT_HOME/.previous.tmp" && mv -T "$AGENT_HOME/.previous.tmp" "$AGENT_HOME/previous"
systemctl restart "$SERVICE"
sleep 5
systemctl is-active --quiet "$SERVICE" || die "$SERVICE is not active after the rollback; see journalctl -u $SERVICE"
printf 'rollback: current -> %s\n' "$previous"
