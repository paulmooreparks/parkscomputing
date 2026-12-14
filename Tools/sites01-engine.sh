#!/usr/bin/env bash
# Runs on sites01. The one way to move a site to a new engine release, so the
# disk check and the image clean-up cannot be skipped:
#
#   sites01-engine.sh space [GB]               check free space (default 5)
#   sites01-engine.sh deploy <service> <tag>   check space, switch, then prune
#   sites01-engine.sh prune [--dry-run]        remove unused engine images
#
# From a workstation, with Windows OpenSSH on PowerShell:
#   ssh sites01 'bash -s -- deploy padmajairam-staging v1.0.12' < Tools/sites01-engine.sh
#   ssh sites01 'bash -s -- prune --dry-run' < Tools/sites01-engine.sh
#
# Background: on 2026-12-14 the disk filled up with old engine images (about
# 1.5 GB each, never removed) and a release stopped halfway. The approach is
# the one in front-office's deploy/sites01-images.sh.
#
# Only the repository ghcr.io/paulmooreparks/parkscomputing-engine is ever
# touched. Nothing here removes another repository's image, a volume or a
# container.
set -euo pipefail

REPO=ghcr.io/paulmooreparks/parkscomputing-engine
COMPOSE_DIR=/opt/sites
MIN_GB=5

# The .env variable that holds each service's engine tag.
tag_var() {
  case $1 in
    parkscomputing)       echo PARKSCOMPUTING_ENGINE_TAG ;;
    padmajairam)          echo PADMAJAIRAM_ENGINE_TAG ;;
    padmajairam-staging)  echo STAGING_ENGINE_TAG ;;
    xfer)                 echo ENGINE_TAG ;;
    *) echo "unknown service '$1' (parkscomputing, padmajairam, padmajairam-staging, xfer)" >&2; return 1 ;;
  esac
}

check_space() {
  local want=${1:-$MIN_GB} root free
  root=$(docker info --format '{{.DockerRootDir}}')
  free=$(df -BG --output=avail "$root" | tail -1 | tr -dc 0-9)
  if [ "$free" -lt "$want" ]; then
    echo "sites01 has only ${free} GB free where Docker keeps its images ($root); a deploy needs at least ${want} GB." >&2
    echo "Nothing was changed. Run 'prune --dry-run' to see which old engine images can go, then 'prune'." >&2
    return 1
  fi
  echo "sites01 free space: ${free} GB (need ${want})"
}

# Removes engine images that no container uses (running or stopped), keeping the
# single newest unused one as a rollback. Images in use are never listed, and
# docker rmi without -f would refuse them anyway.
prune() {
  local dry=$1 used id tags created keep_id="" removed=0
  used=$(docker ps -a -q | xargs -r docker inspect --format '{{.Image}}' | sort -u)
  local rows=""
  # One line per image ID: created|id|tag,tag (this repository's tags only).
  while read -r id; do
    grep -qxF "$id" <<<"$used" && continue
    tags=$(docker images "$REPO" --no-trunc --format '{{.ID}} {{.Repository}}:{{.Tag}}' \
           | awk -v id="$id" '$1==id {print $2}' | grep -v ':<none>$' | paste -sd, - || true)
    [ -n "$tags" ] || continue
    created=$(docker inspect --format '{{.Created}}' "$id")
    rows+="$created|$id|$tags"$'\n'
  done < <(docker images "$REPO" --no-trunc --format '{{.ID}}' | sort -u)

  if [ -z "$rows" ]; then echo "no unused $REPO images"; return 0; fi
  rows=$(printf '%s' "$rows" | sort)          # oldest first; ISO times sort as text
  keep_id=$(printf '%s\n' "$rows" | tail -1 | cut -d'|' -f2)
  while IFS='|' read -r created id tags; do
    if [ "$id" = "$keep_id" ]; then
      echo "keep   ${tags} (newest unused, rollback)"
      continue
    fi
    if [ "$dry" = 1 ]; then
      echo "would remove ${tags}"
    else
      for t in ${tags//,/ }; do
        if docker rmi "$t" >/dev/null 2>&1; then echo "removed ${t}"; removed=$((removed + 1)); fi
      done
    fi
  done <<<"$rows"
  [ "$dry" = 1 ] && echo "dry run: nothing was removed" || echo "removed $removed tags"
}

case ${1:-} in
  space) check_space "${2:-$MIN_GB}" ;;
  prune)
    case ${2:-} in
      --dry-run) prune 1 ;;
      "")        prune 0 ;;
      *) echo "usage: prune [--dry-run]" >&2; exit 2 ;;
    esac ;;
  deploy)
    service=${2:?deploy needs a service}
    tag=${3:?deploy needs a tag}
    var=$(tag_var "$service")
    cd "$COMPOSE_DIR"
    check_space
    backup=".env.before-$service-$tag"
    if ! grep -q "^${var}=" .env; then
      echo "$var is not in $COMPOSE_DIR/.env, so $service would stay on its old tag. Nothing was changed." >&2
      exit 1
    fi
    cp .env "$backup"
    sed -i "s/^${var}=.*/${var}=${tag}/" .env
    if [ "$(grep "^${var}=" .env)" != "${var}=${tag}" ]; then
      echo "$var is not $tag after the change; restoring .env from $backup." >&2
      cp "$backup" .env
      exit 1
    fi
    docker compose pull "$service"
    docker compose up -d --no-deps "$service"
    # Prune only after the new container is healthy; a failed deploy keeps every image.
    state=""
    for _ in $(seq 1 90); do
      state=$(docker inspect --format '{{.State.Health.Status}}' "$service" 2>/dev/null || true)
      [ "$state" = healthy ] && break
      sleep 2
    done
    if [ "$state" != healthy ]; then
      echo "$service is not healthy; nothing was pruned. Rollback: copy $backup over .env and recreate the service." >&2
      exit 1
    fi
    echo "$service is healthy on $tag"
    prune 0 ;;
  *)
    echo "usage: sites01-engine.sh space [GB] | deploy <service> <tag> | prune [--dry-run]" >&2
    exit 2 ;;
esac
