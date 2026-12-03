#!/usr/bin/env bash
set -euo pipefail
export MSYS_NO_PATHCONV=1

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
target="${1:-}"
action="${2:-}"

usage() {
    cat >&2 <<'EOF'
usage: bash deploy/music/music.sh <dev|prod> <command>
  set-role <user name or email> <Admin|Writer|Reader>
  add < list.txt     queue a list of Spotify links or "Artist - Album" lines
  run [count]        let that many list items run now, outside the night window
  pause | resume     stop or restart all music downloads
  status             show the schedule and what is waiting
  scan               look for new albums by the watched artists now
  post-draft <user name or email> <title> < text.md
                     save a post as that person's draft
EOF
    exit 1
}

case "$target" in
    dev) compose_file="docker-compose.yml" ;;
    prod) compose_file="docker-compose.prod.yml" ;;
    *) usage ;;
esac

windows() {
    if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else echo "$1"; fi
}

compose() {
    docker compose -f "$(windows "$repo/deploy/compose/$compose_file")" "$@"
}

api() {
    if [ "$target" = prod ]; then
        compose run --rm --no-deps -T caligo-api "$@"
        return
    fi
    local dll="$repo/src/posts/Caligo.Api/bin/Debug/net8.0/Caligo.Api.dll"
    [ -f "$dll" ] || { echo "build the API first: dotnet build src/posts/Caligo.Api" >&2; exit 1; }
    (
        cd "$repo/src/posts/Caligo.Api"
        export ASPNETCORE_ENVIRONMENT=Development
        export ConnectionStrings__DefaultConnection="Host=localhost;Port=5432;Database=caligodb;Username=postgres;Password=postgres"
        export Database__FallbackToSqlite=false
        export Jwt__Key=0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ Jwt__Issuer=caligo-api Jwt__Audience=caligo-client
        export Logging__LogLevel__Default=Warning
        dotnet "$(windows "$dll")" "$@"
    )
}

case "$action" in
    set-role)
        [ "$#" -eq 4 ] || usage
        api set-role "$3" "$4"
        ;;
    add)
        api music-add
        ;;
    run)
        api music-run "${3:-20}"
        ;;
    pause | resume | status | scan)
        api "music-$action"
        ;;
    post-draft)
        [ "$#" -eq 4 ] || usage
        api post-draft "$3" "$4"
        ;;
    *)
        usage
        ;;
esac
