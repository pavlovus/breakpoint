#!/usr/bin/env bash
# Prepares an Ubuntu 24.04 VM to run the Breakpoint agent (§14.2). Idempotent: safe to run again after a
# change to any file in this folder. Run as root from a checkout of the repository:
#
#   sudo --preserve-env=SSH_CLIENT ADMIN_SSH_CIDR=203.0.113.7/32 bash deploy/vm/bootstrap.sh
#
# ADMIN_SSH_CIDR is the only address allowed to SSH in (ufw; the NSG has the same rule). Get it wrong and
# you lock yourself out: it is checked against the current SSH session before ufw is enabled.
set -euo pipefail

readonly HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly AGENT_HOME=/opt/breakpoint-agent
readonly AGENT_ETC=/etc/breakpoint-agent

log() { printf '\n==> %s\n' "$*"; }
die() { printf 'bootstrap: %s\n' "$*" >&2; exit 1; }

[[ $EUID -eq 0 ]] || die "run as root (sudo)"
[[ -n "${ADMIN_SSH_CIDR:-}" ]] || die "set ADMIN_SSH_CIDR, e.g. ADMIN_SSH_CIDR=203.0.113.7/32"
[[ "$ADMIN_SSH_CIDR" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}/[0-9]{1,2}$ ]] || die "ADMIN_SSH_CIDR must look like 203.0.113.7/32"

# Refuse a CIDR that does not contain the address this session comes from (cloud-init has no session).
# sudo drops SSH_CLIENT unless told to keep it, which would silently skip this check.
if [[ -n "${SUDO_USER:-}" && -z "${SSH_CLIENT:-}" ]]; then
  die "run it as: sudo --preserve-env=SSH_CLIENT ADMIN_SSH_CIDR=<ip>/32 bash $0 (needed for the lock-out check)"
fi
if [[ -n "${SSH_CLIENT:-}" ]]; then
  client_ip="${SSH_CLIENT%% *}"
  python3 - "$client_ip" "$ADMIN_SSH_CIDR" <<'PY' || die "your SSH session ($client_ip) is not in ADMIN_SSH_CIDR=$ADMIN_SSH_CIDR: ufw would lock you out"
import ipaddress, sys
sys.exit(0 if ipaddress.ip_address(sys.argv[1]) in ipaddress.ip_network(sys.argv[2], strict=False) else 1)
PY
fi

log "Base system: UTC, packages"
timedatectl set-timezone UTC
export DEBIAN_FRONTEND=noninteractive
apt-get update -q
# dotnet-runtime-10.0 comes from Ubuntu's own archive (noble-updates/-security): no extra feed to trust (§24).
# The agent is a worker, not a web app: the base runtime is enough (no aspnetcore-runtime).
apt-get install -y -q --no-install-recommends \
  dotnet-runtime-10.0 unattended-upgrades fail2ban chrony nftables ufw python3
systemctl enable --now chrony fail2ban
# Security updates install by themselves (APT::Periodic, read by apt-daily-upgrade.timer).
cat > /etc/apt/apt.conf.d/20auto-upgrades <<'EOF'
APT::Periodic::Update-Package-Lists "1";
APT::Periodic::Unattended-Upgrade "1";
EOF

log "SSH: keys only, no root"
install -m 0644 "$HERE/10-breakpoint-sshd.conf" /etc/ssh/sshd_config.d/10-breakpoint.conf
sshd -t || die "sshd config test failed; not reloading"
systemctl try-reload-or-restart ssh.service

log "journald size cap"
install -d -m 0755 /etc/systemd/journald.conf.d
install -m 0644 "$HERE/99-breakpoint-journald.conf" /etc/systemd/journald.conf.d/99-breakpoint.conf
systemctl restart systemd-journald

log "Swap: 2 GB (1 GB of RAM)"
if ! swapon --show=NAME --noheadings | grep -qx /swapfile; then
  if [[ ! -f /swapfile ]]; then
    fallocate -l 2G /swapfile
    chmod 0600 /swapfile
    mkswap /swapfile
  fi
  swapon /swapfile
fi
grep -q '^/swapfile ' /etc/fstab || echo '/swapfile none swap sw 0 0' >> /etc/fstab

log "Kernel network tuning"
install -m 0644 "$HERE/99-breakpoint-sysctl.conf" /etc/sysctl.d/99-breakpoint.conf
sysctl --quiet --load /etc/sysctl.d/99-breakpoint.conf

log "Service user and layout"
id bpagent >/dev/null 2>&1 || useradd --system --no-create-home --home-dir /nonexistent --shell /usr/sbin/nologin bpagent
install -d -m 0755 -o root -g root "$AGENT_HOME" "$AGENT_HOME/releases" "$AGENT_HOME/bin"
install -d -m 0750 -o root -g bpagent "$AGENT_ETC"
if [[ ! -f "$AGENT_ETC/agent.env" ]]; then
  # Filled in by hand with the snippet shown once at registration (Admin → Agents); see the runbook.
  install -m 0640 -o root -g bpagent /dev/null "$AGENT_ETC/agent.env"
fi
chown root:bpagent "$AGENT_ETC/agent.env"
chmod 0640 "$AGENT_ETC/agent.env"
install -m 0755 "$HERE/deploy.sh" "$HERE/rollback.sh" "$AGENT_HOME/bin/"

log "Egress guard (IMDS/WireServer) and the agent unit"
install -m 0644 "$HERE/egress-guard.nft" "$AGENT_ETC/egress-guard.nft"
install -m 0644 "$HERE/breakpoint-agent-guard.service" /etc/systemd/system/breakpoint-agent-guard.service
install -m 0644 "$HERE/breakpoint-agent.service" /etc/systemd/system/breakpoint-agent.service
systemctl daemon-reload
systemctl enable breakpoint-agent-guard.service breakpoint-agent.service
systemctl restart breakpoint-agent-guard.service
nft list table inet breakpoint_agent_guard >/dev/null

log "Firewall: deny incoming except SSH from $ADMIN_SSH_CIDR"
ufw default deny incoming
ufw default allow outgoing
ufw allow from "$ADMIN_SSH_CIDR" to any port 22 proto tcp comment 'admin ssh'
ufw --force enable

if [[ -s "$AGENT_ETC/agent.env" && -e "$AGENT_HOME/current" ]]; then
  log "Restarting the agent"
  systemctl restart breakpoint-agent.service
else
  log "Agent not started yet: fill $AGENT_ETC/agent.env and deploy a release (docs/runbooks/vm-setup.md)"
fi

log "Done"
