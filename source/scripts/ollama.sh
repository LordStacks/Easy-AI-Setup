set -e
dpkg --configure -a >/dev/null 2>&1 || true
if ! command -v ollama >/dev/null 2>&1; then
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
if ! curl -s --max-time 2 http://127.0.0.1:11434 >/dev/null; then
  systemctl start ollama 2>/dev/null || (OLLAMA_HOST=0.0.0.0:11434 nohup ollama serve >/tmp/ollama.log 2>&1 &)
fi
for _ in $(seq 1 20); do curl -s --max-time 2 http://127.0.0.1:11434 >/dev/null && { say "Ollama is running."; exit 0; }; sleep 1; done
die "Ollama is installed but did not start."
