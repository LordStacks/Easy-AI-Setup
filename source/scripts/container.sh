# NAME IMAGES PORT INNER RUN and DOMAIN are set above by the app
set -e
start_docker
IMG=""
for i in $IMAGES; do
  say "Downloading $i"
  if docker pull "$i"; then IMG="$i"; break; fi
  say "That address failed. Trying the next one..."
done
[ -n "$IMG" ] || die "Could not download $NAME."
case "$NAME" in
  n8n)
    mkdir -p /opt/n8n
    [ -f /opt/n8n/.encryption_key ] || secret 16 > /opt/n8n/.encryption_key
    KEY=$(tr -d '\r\n' < /opt/n8n/.encryption_key)
    ZONE=$(timedatectl show -p Timezone --value 2>/dev/null || true); [ -n "$ZONE" ] || ZONE=$(cat /etc/timezone 2>/dev/null || echo UTC)
    RUN="$RUN -e N8N_ENCRYPTION_KEY=$KEY -e GENERIC_TIMEZONE=$ZONE -e TZ=$ZONE"
    # No web address given this time: keep whatever n8n already uses.
    if [ -z "$DOMAIN_SET" ]; then DOMAIN=$(docker inspect n8n --format '{{range .Config.Env}}{{println .}}{{end}}' 2>/dev/null | sed -n 's/^N8N_HOST=n8n\.//p' || true); fi
    if [ -n "$DOMAIN" ]; then
      RUN="$RUN -e N8N_HOST=n8n.$DOMAIN -e N8N_PROTOCOL=https -e N8N_PROXY_HOPS=1 -e N8N_SECURE_COOKIE=true -e WEBHOOK_URL=https://n8n.$DOMAIN/ -e N8N_EDITOR_BASE_URL=https://n8n.$DOMAIN/"
    else
      RUN="$RUN -e N8N_SECURE_COOKIE=false"
    fi ;;
  langflow)
    f=/opt/ai/langflow.env; mkdir -p /opt/ai
    [ -n "$(get_env $f LANGFLOW_SUPERUSER_PASSWORD)" ] || set_env $f LANGFLOW_SUPERUSER_PASSWORD "$(password)"
    chmod 600 $f
    RUN="$RUN --env-file $f" ;;
  openhands)
    # It runs as its own user, which must be able to write in the projects folder.
    mkdir -p /opt/ai/openhands-projects; chown 10001:10001 /opt/ai/openhands-projects ;;
esac
if docker ps -a --format '{{.Names}}' | grep -qx "$NAME"; then
  say "Replacing the old $NAME container. Its data is kept."
  docker rm -f "$NAME" >/dev/null
fi
docker run -d --name "$NAME" --restart unless-stopped -p "0.0.0.0:$PORT:$INNER" --add-host=host.docker.internal:host-gateway $RUN "$IMG"
wait_ready "$PORT"
