set -e
# Ollama runs in Windows on this PC (AMD or Intel graphics). Server apps look for it on the Docker
# bridge, so this passes their requests on. It listens on the bridge only, not on your network.
systemctl disable --now ollama >/dev/null 2>&1 || true
command -v socat >/dev/null 2>&1 || { apt-get update -qq; apt-get install -y -qq socat; }
cat > /etc/systemd/system/ollama-relay.service <<'U'
[Unit]
Description=Passes Ollama requests from Docker to Windows
After=docker.service network-online.target
[Service]
ExecStart=/bin/bash -c 'exec socat TCP-LISTEN:11434,bind=172.17.0.1,fork,reuseaddr TCP:$(ip route show default | cut -d" " -f3 | head -n1):11434'
Restart=always
RestartSec=3
[Install]
WantedBy=multi-user.target
U
systemctl daemon-reload
systemctl enable ollama-relay >/dev/null 2>&1
systemctl restart ollama-relay
for _ in $(seq 1 15); do curl -s --max-time 2 http://172.17.0.1:11434 >/dev/null && { say "Server apps can reach Ollama."; exit 0; }; sleep 1; done
die "Ubuntu could not reach Ollama in Windows. A firewall may be blocking it."
