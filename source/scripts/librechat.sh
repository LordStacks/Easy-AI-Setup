set -e
start_docker
R=/opt/ai/librechat; mkdir -p /opt/ai
if [ -d "$R/.git" ]; then cd "$R"; git pull --ff-only || die "Could not update the LibreChat files."; else git clone --depth 1 https://github.com/danny-avila/LibreChat "$R"; cd "$R"; fi
if [ ! -f .env ]; then
  cp .env.example .env
  set_env .env CREDS_KEY "$(secret 32)"; set_env .env CREDS_IV "$(secret 16)"
  set_env .env JWT_SECRET "$(secret 32)"; set_env .env JWT_REFRESH_SECRET "$(secret 32)"
  set_env .env MEILI_MASTER_KEY "$(secret 16)"; set_env .env ADMIN_PANEL_SESSION_SECRET "$(secret 32)"
  set_env .env UID 1000; set_env .env GID 1000; set_env .env ADMIN_PANEL_PORT 3081
fi
[ -f librechat.yaml ] || cat > librechat.yaml <<'Y'
version: 1.3.19
endpoints:
  allowedAddresses:
    - 'host.docker.internal:11434'
  custom:
    - name: 'Ollama'
      apiKey: 'ollama'
      baseURL: 'http://host.docker.internal:11434/v1/'
      models:
        default: ['llama3.2']
        fetch: true
      titleConvo: true
      titleModel: 'current_model'
      modelDisplayLabel: 'Ollama'
Y
[ -f docker-compose.override.yml ] || cat > docker-compose.override.yml <<'Y'
services:
  api:
    volumes:
      - type: bind
        source: ./librechat.yaml
        target: /app/librechat.yaml
Y
mkdir -p images uploads logs skill data-node meili_data_v1.35.1
chown -R 1000:1000 images uploads logs skill data-node meili_data* .env librechat.yaml
docker compose pull; docker compose up -d
wait_ready 3080
