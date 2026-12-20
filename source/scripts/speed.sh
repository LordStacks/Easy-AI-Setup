# Settings that make Ollama faster, kept in their own file so that switching this off puts everything back.
SPEED=/etc/systemd/system/ollama.service.d/ai-installer-speed.conf
speed_state() { if [ ! -f /etc/systemd/system/ollama.service ]; then echo "@speed|none"; elif [ -f "$SPEED" ]; then echo "@speed|on"; else echo "@speed|off"; fi; }
restart_ollama() {
  systemctl daemon-reload 2>/dev/null || true
  if systemctl is-active -q ollama 2>/dev/null; then systemctl restart ollama || return 1; fi
  up
}
speed_on() {
  [ -f /etc/systemd/system/ollama.service ] || { echo "ERROR: Ollama is not set up as a service in Ubuntu."; return 1; }
  mkdir -p "$(dirname "$SPEED")"
  # A model stays ready for 30 minutes instead of 5, and is read from the M.2 drive in bigger steps.
  # Left out on purpose: OLLAMA_KV_CACHE_TYPE, because some models do not start with it.
  cat > "$SPEED" <<'U'
[Service]
Environment="OLLAMA_KEEP_ALIVE=30m"
ExecStartPre=-+/bin/sh -c 'd=$$(findmnt -no SOURCE / | head -n1); [ ! -b "$$d" ] || blockdev --setra 8192 "$$d"'
U
  if ! restart_ollama; then rm -f "$SPEED"; restart_ollama; echo "ERROR: Ollama did not start with these settings, so they were taken back."; return 1; fi
  speed_state
}
speed_off() {
  rm -f "$SPEED"; local d; d=$(findmnt -no SOURCE / | head -n1); [ ! -b "$d" ] || blockdev --setra 256 "$d" 2>/dev/null || true
  restart_ollama; speed_state
}
# Reads at most 4 GB of the biggest model straight from the drive. Nothing is written.
speed_test() {
  local d f size n out; d=$(main_store); [ -n "$d" ] || { echo "ERROR: There is no model to read yet. Install one first."; return 1; }
  read -r size f < <(find "$d/blobs" -maxdepth 1 -type f -name 'sha256-*' ! -name '*-partial*' -printf '%s %p\n' | sort -rn | head -n1)
  [ "${size:-0}" -gt 500000000 ] || { echo "ERROR: The models on this PC are too small for a fair test."; return 1; }
  n=$((size / 4194304)); [ "$n" -le 1024 ] || n=1024
  out=$(LC_ALL=C dd if="$f" of=/dev/null bs=4M count=$n iflag=direct 2>&1 | tail -n1) || { echo "ERROR: The drive could not be read."; return 1; }
  awk -v b="$((n * 4194304))" -v big="$size" '{for(i=1;i<=NF;i++) if($(i+1)=="s,") s=$i} END{if(s>0) printf "@read|%.2f|%.1f|%.0f\n", b/s/1e9, big/1e9, big/(b/s)}' <<< "$out"
}
