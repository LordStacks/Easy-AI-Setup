set -e
start_docker
R=/opt/ai/khoj; mkdir -p "$R"; cd "$R"
curl -fsSL https://raw.githubusercontent.com/khoj-ai/khoj/master/docker-compose.yml -o docker-compose.yml.new && mv docker-compose.yml.new docker-compose.yml
if [ ! -f .env ]; then set_env .env KHOJ_PW "$(password)"; set_env .env KHOJ_KEY "$(secret 32)"; chmod 600 .env; fi
MODEL=$(ollama list 2>/dev/null | awk 'NR>1{print $1; exit}')
cat > docker-compose.override.yml <<Y
services:
  database: {restart: unless-stopped}
  sandbox: {restart: unless-stopped}
  search: {restart: unless-stopped}
  computer:
    restart: unless-stopped
    ports: !override
      - "127.0.0.1:5900:5900"
  server:
    restart: unless-stopped
    environment:
      - KHOJ_ADMIN_EMAIL=admin@localhost.local
      - KHOJ_ADMIN_PASSWORD=\${KHOJ_PW}
      - KHOJ_DJANGO_SECRET_KEY=\${KHOJ_KEY}
      - OPENAI_BASE_URL=http://host.docker.internal:11434/v1/
      - KHOJ_DEFAULT_CHAT_MODEL=${MODEL:-qwen3}
Y
docker compose pull --ignore-pull-failures || die "Could not download the new version."
docker compose up -d
wait_ready 42110
