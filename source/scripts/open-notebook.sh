set -e
start_docker
R=/opt/ai/open-notebook; mkdir -p "$R"; cd "$R"
curl -fsSL https://raw.githubusercontent.com/lfnovo/open-notebook/main/docker-compose.yml -o docker-compose.yml.new && mv docker-compose.yml.new docker-compose.yml
if [ ! -f .env ]; then
  set_env .env OPEN_NOTEBOOK_ENCRYPTION_KEY "$(secret 32)"
  set_env .env OPEN_NOTEBOOK_PASSWORD "$(password)"
  set_env .env SURREAL_USER root; set_env .env SURREAL_PASSWORD "$(secret 16)"
  chmod 600 .env
fi
cat > docker-compose.override.yml <<'Y'
services:
  open_notebook:
    environment:
      - OLLAMA_API_BASE=http://host.docker.internal:11434
    extra_hosts:
      - "host.docker.internal:host-gateway"
Y
docker compose pull --ignore-pull-failures || die "Could not download the new version."
docker compose up -d
wait_ready 8502
