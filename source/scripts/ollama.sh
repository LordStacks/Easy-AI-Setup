set -e
running_ollama() { curl -s --max-time 3 http://127.0.0.1:11434/api/version | sed -n 's/.*"version" *: *"\([^"]*\)".*/\1/p'; }
# Asking a port nothing listens on makes Ollama report only the version of the installed program.
installed_ollama() { OLLAMA_HOST=127.0.0.1:9 ollama --version 2>&1 | sed -n 's/.*version is \([0-9][^ ]*\).*/\1/p' | tail -n1; }
# Some models only come in MLX format. Ollama's installer leaves that part out, and wipes it on every update.
# It is an extra download for NVIDIA cards. Sets ADDED=1 when Ollama has to restart to use it.
add_mlx() {
  local smi ver cuda root dir tmp want got
  ADDED=""
  [ "$(uname -m)" = x86_64 ] || return 0
  smi=$(command -v nvidia-smi || echo /usr/lib/wsl/lib/nvidia-smi); [ -x "$smi" ] || return 0
  "$smi" -L 2>/dev/null | grep -q '^GPU' || return 0
  ver=$(installed_ollama); [ -n "$ver" ] || return 0
  root=$(dirname "$(dirname "$(readlink -f "$(command -v ollama)")")"); dir=$root/lib/ollama/mlx_cuda_v13
  [ "$(cat "$dir/.ai-installer" 2>/dev/null)" != "$ver" ] || return 0
  cuda=$("$smi" 2>/dev/null | sed -n 's/.*CUDA[A-Za-z ]*Version: *\([0-9][0-9]*\).*/\1/p' | head -n1)
  if [ -n "$cuda" ] && [ "$cuda" -lt 13 ]; then say "NOTE: MLX models need a newer NVIDIA driver. Update the driver in Windows, then add the model again. Other models work."; return 0; fi
  if [ "$(df -Pk "$root" | awk 'NR==2{print $4}')" -lt 5000000 ]; then say "NOTE: Not enough free space for MLX support (5 GB). Other models work."; return 0; fi
  command -v zstd >/dev/null 2>&1 || { apt-get update -qq; apt-get install -y -qq zstd; } || return 0
  say "Adding support for MLX models (about 1.1 GB). This can take a few minutes..."
  rm -rf "${root:?}"/mlx-download.*
  tmp=$(mktemp -d "$root/mlx-download.XXXXXX") || return 0
  local base=https://github.com/ollama/ollama/releases/download/v$ver file=ollama-linux-amd64-mlx.tar.zst
  want=$(curl -fsSL --connect-timeout 15 --retry 3 "$base/sha256sum.txt" | awk -v f="./$file" '$2==f{print $1}')
  if [ -n "$want" ] && curl -fsSL --connect-timeout 15 --retry 3 "$base/$file" -o "$tmp/mlx.zst"; then
    got=$(sha256sum "$tmp/mlx.zst" | cut -d' ' -f1)
    if [ "$got" != "$want" ]; then say "NOTE: The MLX download was damaged, so it was not used. Add the model again to retry."
    elif rm -rf "$dir"; zstd -dc "$tmp/mlx.zst" | tar xf - -C "$root" && [ -f "$dir/libmlxc.so" ]; then echo "$ver" > "$dir/.ai-installer"; ADDED=1; say "MLX support is added."
    else rm -rf "$dir"; say "NOTE: MLX support could not be unpacked. Add the model again to retry."; fi
  else say "NOTE: MLX support could not be downloaded. Other models work. Add the model again to retry."; fi
  rm -rf "$tmp"
}
# Remember how Ollama is running now, so an update can start it again the same way.
OLDPID=$(pgrep -xo ollama || true); OLDUSER=""; OLDENV=(); MANAGED=""
if [ -n "$OLDPID" ]; then
  OLDUSER=$(stat -c %U "/proc/$OLDPID"); mapfile -d '' OLDENV < "/proc/$OLDPID/environ"
  if grep -q 'ollama\.service' "/proc/$OLDPID/cgroup" 2>/dev/null; then MANAGED=1; fi
fi
dpkg --configure -a >/dev/null 2>&1 || true
if [ -n "$UPDATE" ] || ! command -v ollama >/dev/null 2>&1; then
  say "Installing the tools Ollama needs..."
  apt-get update -qq || true
  apt-get install -y -qq curl ca-certificates zstd pciutils openssl || die "Could not install curl and zstd."
  ok=0
  for u in https://ollama.com/install.sh https://raw.githubusercontent.com/ollama/ollama/main/scripts/install.sh; do
    say "Downloading the Ollama installer from $u"
    if curl -fsSL --connect-timeout 15 "$u" -o /tmp/ollama-install.sh; then ok=1; break; fi
  done
  [ "$ok" = 1 ] || die "Could not download Ollama. Check your internet connection."
  sh /tmp/ollama-install.sh
else
  say "Ollama is already installed."
fi
# Containers reach Ollama through the Docker bridge, so it has to listen beyond localhost.
conf=/etc/systemd/system/ollama.service.d/network.conf
if [ ! -f "$conf" ]; then
  mkdir -p "$(dirname "$conf")"
  printf '[Service]\nEnvironment="OLLAMA_HOST=0.0.0.0:11434"\n' > "$conf"
  systemctl daemon-reload 2>/dev/null || true
  systemctl restart ollama 2>/dev/null || true
fi
# The installer only restarts Ollama when systemd is fully up. Without this the old version keeps running.
add_mlx
WANT=$(installed_ollama); WAS=$(pgrep -xo ollama || true)
if [ -n "$(running_ollama)" ] && { [ -n "$ADDED" ] || { [ -n "$WANT" ] && [ "$(running_ollama)" != "$WANT" ]; }; }; then
  say "Restarting Ollama so the new version is used..."
  systemctl daemon-reload 2>/dev/null || true
  if [ -z "$OLDPID" ] || [ -n "$MANAGED" ]; then systemctl restart ollama 2>/dev/null || true; sleep 2; fi
  if [ "$(running_ollama)" != "$WANT" ] || [ "$(pgrep -xo ollama || true)" = "$WAS" ]; then
    [ -z "$MANAGED" ] || systemctl stop ollama 2>/dev/null || true
    pkill -x ollama 2>/dev/null || true
    for _ in $(seq 1 15); do pgrep -x ollama >/dev/null || break; sleep 1; done
    # Same user and settings as before, so it finds the same models.
    if [ -n "$OLDPID" ]; then nohup setsid runuser -u "$OLDUSER" -- env -i "${OLDENV[@]}" "$(command -v ollama)" serve >/tmp/ollama.log 2>&1 & sleep 2; fi
  fi
fi
if ! curl -s --max-time 2 http://127.0.0.1:11434 >/dev/null; then
  systemctl start ollama 2>/dev/null || (OLLAMA_HOST=0.0.0.0:11434 nohup ollama serve >/tmp/ollama.log 2>&1 &)
fi
for _ in $(seq 1 20); do
  if curl -s --max-time 2 http://127.0.0.1:11434 >/dev/null; then
    have=$(running_ollama); want=$(installed_ollama)
    if [ -n "$UPDATE" ] && [ -n "$want" ] && [ "$have" != "$want" ]; then die "Ollama $want is installed, but version $have is still running. Restart the computer to finish the update."; fi
    say "Ollama ${have:-} is running."; exit 0
  fi
  sleep 1
done
die "Ollama is installed but did not start."
