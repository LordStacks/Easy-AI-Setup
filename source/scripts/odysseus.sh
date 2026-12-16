set -e
start_docker
D=/opt/odysseus; FRESH=0
if [ -d "$D/.git" ]; then
  say "Updating Odysseus..."
  cd "$D"; git config --global --add safe.directory "$D" || true
  B=$(git rev-parse --abbrev-ref HEAD)
  git fetch --depth 1 origin "$B" || die "Could not download the new version of Odysseus."
  # Its history is rewritten now and then, so a normal pull fails. Keep any files you edited as a git stash.
  git diff --quiet HEAD || git -c user.name=ai-installer -c user.email=ai-installer@localhost stash push -q || die "Could not set your edited files aside."
  git reset -q --hard FETCH_HEAD
  say "Odysseus files are now at $(git log -1 --format='%h from %cs')."
else
  ok=0; FRESH=1
  for r in https://github.com/odysseus-dev/odysseus.git https://github.com/pewdiepie-archdaemon/odysseus.git; do
    if git clone --depth 1 "$r" "$D"; then ok=1; break; fi
    rm -rf "$D"
  done
  [ "$ok" = 1 ] || die "Could not download Odysseus."
  cd "$D"
fi
[ -f .env ] || cp .env.example .env 2>/dev/null || touch .env
set_env .env APP_BIND 0.0.0.0
set_env .env APP_PORT 7000
set_env .env AUTH_ENABLED true
set_env .env OLLAMA_BASE_URL http://host.docker.internal:11434
O="http://localhost:7000,http://127.0.0.1:7000"
[ -z "$DOMAIN" ] || O="$O,http://odysseus.$DOMAIN:7000,http://odysseus.$DOMAIN,https://odysseus.$DOMAIN"
if [ -n "$DOMAIN_SET" ] || [ "$FRESH" = 1 ]; then set_env .env ALLOWED_ORIGINS "$O"; fi
# Only a first install sets the password. Later runs must not, or the saved login would stop matching.
if [ "$FRESH" = 1 ]; then
  set_env .env ODYSSEUS_ADMIN_USER admin
  set_env .env ODYSSEUS_ADMIN_PASSWORD "$(password)"
fi
chmod 600 .env
docker compose pull --ignore-pull-failures || true
docker compose up -d --build
wait_ready 7000
