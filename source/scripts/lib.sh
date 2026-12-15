export DEBIAN_FRONTEND=noninteractive
say() { echo "$*"; }
die() { echo "ERROR: $*"; exit 1; }
start_docker() { systemctl start docker 2>/dev/null || service docker start >/dev/null 2>&1 || true; command -v docker >/dev/null 2>&1 || die "Docker is not installed in Ubuntu."; }
secret() { openssl rand -hex "${1:-16}"; }
# set_env FILE KEY VALUE
set_env() {
  touch "$1"
  if grep -q "^$2=" "$1"; then sed -i "s|^$2=.*|$2=$3|" "$1"; else echo "$2=$3" >> "$1"; fi
}
get_env() { grep "^$2=" "$1" 2>/dev/null | tail -n1 | cut -d= -f2-; }
wait_ready() {
  say "Waiting for it to answer on port $1..."
  for _ in $(seq 1 60); do
    if curl -s -o /dev/null --max-time 3 "http://127.0.0.1:$1/"; then say "It is up on port $1."; return 0; fi
    sleep 2
  done
  say "NOTE: no answer on port $1 yet. Large apps can need a few more minutes on first start."
}
# The password you typed, or a random one
password() { if [ -n "$PASS" ]; then printf '%s' "$PASS"; else secret 8; fi; }
