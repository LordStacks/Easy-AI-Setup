set -e
start_docker
R=/opt/ai/dify; mkdir -p /opt/ai
TAG=$(git ls-remote --tags --refs https://github.com/langgenius/dify | sed 's|.*refs/tags/||' | grep -E '^[0-9]+\.[0-9]+\.[0-9]+$' | sort -V | tail -n1)
[ -n "$TAG" ] || die "Could not find the current Dify version."
if [ ! -d "$R/.git" ]; then git clone --depth 1 --branch "$TAG" https://github.com/langgenius/dify "$R"
else cd "$R"; git fetch --depth 1 origin tag "$TAG" && git checkout -q "$TAG"; fi
cd "$R/docker"
[ -f .env ] || cp .env.example .env
[ -n "$(get_env .env DIFY_AGENT_LOCAL_SANDBOX_AUTH_TOKEN)" ] || set_env .env DIFY_AGENT_LOCAL_SANDBOX_AUTH_TOKEN "$(secret 32)"
set_env .env EXPOSE_NGINX_PORT 8088
set_env .env EXPOSE_NGINX_SSL_PORT 8443
docker compose pull --ignore-pull-failures || die "Could not download the new version."
docker compose up -d
wait_ready 8088
