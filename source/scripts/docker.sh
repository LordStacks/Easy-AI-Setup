set -e
dpkg --configure -a >/dev/null 2>&1 || true
if ! command -v docker >/dev/null 2>&1; then
  say "Installing Docker in Ubuntu..."
  apt-get update -qq
  apt-get install -y -qq ca-certificates curl git openssl
  install -m 0755 -d /etc/apt/keyrings
  curl -fsSL --connect-timeout 15 --retry 3 https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc || die "Could not reach download.docker.com."
  chmod a+r /etc/apt/keyrings/docker.asc
  . /etc/os-release
  printf 'Types: deb\nURIs: https://download.docker.com/linux/ubuntu\nSuites: %s\nComponents: stable\nSigned-By: /etc/apt/keyrings/docker.asc\n' "${UBUNTU_CODENAME:-$VERSION_CODENAME}" > /etc/apt/sources.list.d/docker.sources
  apt-get update -qq
  apt-get install -y -qq docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
else
  say "Docker is already installed."
fi
command -v git >/dev/null 2>&1 && command -v openssl >/dev/null 2>&1 || { apt-get update -qq; apt-get install -y -qq git openssl; }
systemctl enable docker >/dev/null 2>&1 || true
start_docker
docker info >/dev/null 2>&1 || die "Docker is installed but not running. Restart the computer and try again."
say "Docker is running."
