#!/usr/bin/env bash
# Installs an agent release and switches to it (§14.3). Run as root on the VM:
#
#   sudo /opt/breakpoint-agent/bin/deploy.sh breakpoint-agent-<buildId>.tar.gz <buildId>
#
# 1. waits until no run is active (the agent's state file), at most 10 min;
# 2. extracts to releases/<buildId>; 3. switches the `current` symlink atomically, remembering `previous`;
# 4. restarts the service and checks it came up, rolling back by itself if not; 5. keeps the last 3 releases.
set -euo pipefail

readonly AGENT_HOME=/opt/breakpoint-agent
readonly RELEASES="$AGENT_HOME/releases"
readonly STATE_FILE=/run/breakpoint-agent/state
readonly SERVICE=breakpoint-agent.service
readonly KEEP=3
readonly IDLE_WAIT_SECONDS="${IDLE_WAIT_SECONDS:-600}"

die() { printf 'deploy: %s\n' "$*" >&2; exit 1; }
log() { printf 'deploy: %s\n' "$*"; }

[[ $EUID -eq 0 ]] || die "run as root (sudo)"
[[ $# -eq 2 ]] || die "usage: deploy.sh <tarball> <buildId>"
readonly TARBALL="$1" BUILD_ID="$2"
[[ -f "$TARBALL" ]] || die "no such file: $TARBALL"
[[ "$BUILD_ID" =~ ^[A-Za-z0-9._-]+$ ]] || die "buildId may only contain letters, digits, . _ -"
readonly TARGET="$RELEASES/$BUILD_ID"

# Never restart the agent in the middle of someone's test. No state file = service not running.
wait_until_idle() {
  local waited=0
  while [[ -f "$STATE_FILE" ]] && [[ "$(cat "$STATE_FILE" 2>/dev/null)" == running* ]]; do
    (( waited >= IDLE_WAIT_SECONDS )) && die "a run is still active after ${IDLE_WAIT_SECONDS}s ($(cat "$STATE_FILE")); aborting, nothing changed"
    (( waited % 60 == 0 )) && log "waiting for the active run to end ($(cat "$STATE_FILE"))"
    sleep 5
    waited=$(( waited + 5 ))
  done
}

# ln -sfn alone is unlink + symlink (a moment with no `current`); rename(2) via mv -T replaces it atomically.
point() { # point <link name> <release dir>
  ln -sfn "$2" "$AGENT_HOME/.$1.tmp"
  mv -T "$AGENT_HOME/.$1.tmp" "$AGENT_HOME/$1"
}

restart_and_check() {
  # Type=notify: `restart` returns when the agent signalled READY or failed to start.
  systemctl restart "$SERVICE" || return 1
  sleep 5 # a config error makes the host throw right after READY; Restart=always would hide it
  systemctl is-active --quiet "$SERVICE"
}

if [[ -d "$TARGET" ]]; then
  log "release $BUILD_ID already extracted; redeploying it"
else
  staging="$(mktemp -d "$RELEASES/.staging.XXXXXX")"
  trap 'rm -rf "$staging"' EXIT
  tar -xzf "$TARBALL" -C "$staging" --no-same-owner
  [[ -f "$staging/Breakpoint.Agent.dll" ]] || die "the tarball has no Breakpoint.Agent.dll at its root"
  chmod -R u=rwX,go=rX "$staging"
  mv -T "$staging" "$TARGET"
  trap - EXIT
fi
# tar restores the archive's directory mtime; pruning below orders releases by when they were deployed.
touch "$TARGET"

wait_until_idle

old="$(readlink "$AGENT_HOME/current" 2>/dev/null || true)"
old_previous="$(readlink "$AGENT_HOME/previous" 2>/dev/null || true)"
point current "$TARGET"
if [[ -n "$old" && "$old" != "$TARGET" ]]; then
  point previous "$old"
fi
log "current -> $TARGET"

if ! restart_and_check; then
  journalctl -u "$SERVICE" -n 30 --no-pager >&2 || true
  if [[ -n "$old" && "$old" != "$TARGET" ]]; then
    log "the new release did not start: rolling back to $old"
    point current "$old"
    # Leave the links as they were before this deploy, so rollback.sh still means "the release before".
    if [[ -n "$old_previous" ]]; then point previous "$old_previous"; else rm -f "$AGENT_HOME/previous"; fi
    restart_and_check || die "the previous release does not start either; see journalctl -u $SERVICE"
    die "deploy of $BUILD_ID failed; rolled back to $(basename "$old")"
  fi
  die "deploy of $BUILD_ID failed and there is no previous release"
fi
log "$SERVICE is active on $BUILD_ID"

# Keep the newest $KEEP releases, and never delete what current/previous point to.
keep_current="$(readlink -f "$AGENT_HOME/current")"
keep_previous="$(readlink -f "$AGENT_HOME/previous" 2>/dev/null || true)"
ls -1dt "$RELEASES"/*/ 2>/dev/null | sed 's:/$::' | tail -n +$(( KEEP + 1 )) | while read -r release; do
  [[ "$release" == "$keep_current" || "$release" == "$keep_previous" ]] && continue
  log "removing old release $(basename "$release")"
  rm -rf -- "$release"
done
