#!/usr/bin/env bash
# Regression test for deploy.sh / rollback.sh with a stub systemctl. Destructive to /opt and /run: run it only
# in a throwaway Ubuntu container, e.g. from the repository root:
#   docker run --rm --network none -u root --entrypoint bash -v "$PWD/deploy/vm:/scripts:ro" <ubuntu-image> /scripts/test-deploy.sh
set -uo pipefail
fail=0
check() { if eval "$2"; then echo "PASS $1"; else echo "FAIL $1"; fail=1; fi; }

mkdir -p /usr/local/bin /opt/breakpoint-agent/releases /opt/breakpoint-agent/bin /run/breakpoint-agent /work
cat > /usr/local/bin/systemctl <<'S'
#!/usr/bin/env bash
# "Broken" releases contain a file named BROKEN: is-active fails while current points to one.
case "$1" in
  restart) echo "restart $(readlink /opt/breakpoint-agent/current)" >> /work/restarts; exit 0 ;;
  is-active) [[ ! -e /opt/breakpoint-agent/current/BROKEN ]] ;;
esac
S
printf '#!/bin/sh\necho "(journal)"\n' > /usr/local/bin/journalctl
chmod +x /usr/local/bin/systemctl /usr/local/bin/journalctl
cp /scripts/deploy.sh /scripts/rollback.sh /opt/breakpoint-agent/bin/
D=/opt/breakpoint-agent/bin/deploy.sh; R=/opt/breakpoint-agent/bin/rollback.sh; A=/opt/breakpoint-agent

mk() { # mk <name> [broken]
  rm -rf /work/pkg && mkdir -p /work/pkg && echo "$1" > /work/pkg/Breakpoint.Agent.dll
  [[ "${2:-}" == broken ]] && touch /work/pkg/BROKEN
  tar -czf "/work/$1.tar.gz" -C /work/pkg .
}
for r in r1 r2 r3 r4; do mk $r; done; mk r5 broken
mkdir -p /work/bad && echo x > /work/bad/other.txt && tar -czf /work/nodll.tar.gz -C /work/bad .

$D /work/r1.tar.gz r1 >/dev/null
check "first deploy points current at r1" '[[ $(readlink $A/current) == $A/releases/r1 ]]'
check "no previous after first deploy" '[[ ! -e $A/previous ]]'
check "release files readable by others" '[[ $(stat -c %a $A/releases/r1/Breakpoint.Agent.dll) == 644 ]]'

$D /work/r2.tar.gz r2 >/dev/null; sleep 1; $D /work/r3.tar.gz r3 >/dev/null; sleep 1; $D /work/r4.tar.gz r4 >/dev/null
check "current r4, previous r3" '[[ $(readlink $A/current) == $A/releases/r4 && $(readlink $A/previous) == $A/releases/r3 ]]'
check "keeps 3 releases" '[[ $(ls $A/releases | tr "\n" " ") == "r2 r3 r4 " ]]' || ls -la $A/releases
check "no leftover staging or tmp links" '[[ -z $(ls -A $A/releases | grep "^\.") && ! -e $A/.current.tmp ]]'

out=$($D /work/r5.tar.gz r5 2>&1); code=$?
check "broken release fails the deploy" '[[ $code -ne 0 ]]'
check "and rolls back to r4" '[[ $(readlink $A/current) == $A/releases/r4 ]]'
check "previous is still r3" '[[ $(readlink $A/previous) == $A/releases/r3 ]]'
check "message says rolled back" '[[ $out == *"rolled back to r4"* ]]'

$R >/dev/null
check "rollback goes to r3" '[[ $(readlink $A/current) == $A/releases/r3 && $(readlink $A/previous) == $A/releases/r4 ]]'
$R >/dev/null
check "a second rollback swaps back" '[[ $(readlink $A/current) == $A/releases/r4 ]]'
echo "  (after rollback current=$(readlink $A/current) previous=$(readlink $A/previous))"

echo "running 1234" > /run/breakpoint-agent/state
before=$(readlink $A/current)
out=$(IDLE_WAIT_SECONDS=5 $D /work/r1.tar.gz r1b 2>&1); code=$?
check "active run blocks the deploy" '[[ $code -ne 0 && $out == *"still active"* ]]'
check "and changes nothing" '[[ $(readlink $A/current) == "$before" ]]'
echo idle > /run/breakpoint-agent/state
( sleep 3; echo idle > /run/breakpoint-agent/state ) &

out=$($D /work/nodll.tar.gz r9 2>&1); code=$?
check "tarball without the dll is refused" '[[ $code -ne 0 && ! -e $A/releases/r9 ]]'
out=$($D /work/r1.tar.gz "../evil" 2>&1); code=$?
check "path-like build id is refused" '[[ $code -ne 0 ]]'
exit $fail
