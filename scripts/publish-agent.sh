#!/usr/bin/env bash
# Builds the agent release tarball for a manual deploy (§14.3; the pipeline builds the same in M5):
#   scripts/publish-agent.sh            -> artifacts/breakpoint-agent-<buildId>.tar.gz
#   scp artifacts/breakpoint-agent-<buildId>.tar.gz azureuser@<vm>:/tmp/
#   ssh azureuser@<vm> sudo /opt/breakpoint-agent/bin/deploy.sh /tmp/breakpoint-agent-<buildId>.tar.gz <buildId>
# Framework-dependent and portable (no runtime identifier): built on an arm64 Mac, runs on the x64 VM.
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."
[[ -z "$(git status --porcelain -- src)" ]] || { echo "publish-agent: src has uncommitted changes; commit first so the build id means something" >&2; exit 1; }
build_id="${1:-$(date -u +%Y%m%d%H%M)-$(git rev-parse --short HEAD)}"
out="artifacts/agent-$build_id"

rm -rf "$out"
dotnet publish src/Breakpoint.Agent -c Release -o "$out" --nologo -v quiet
tarball="artifacts/breakpoint-agent-$build_id.tar.gz"
tar -czf "$tarball" -C "$out" .
echo "$tarball (build id: $build_id)"
