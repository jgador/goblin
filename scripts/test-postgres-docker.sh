#!/usr/bin/env bash
set -euo pipefail

checkout=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)
cd -- "$checkout"
checksum=$(printf '%s' "$checkout" | sha256sum)
checkout_key=${checksum%% *}
container_name="goblin-postgres-test-${checkout_key:0:12}"

# Lock the checkout directory so artifact cleanup cannot unlink the lock.
exec 9<"$checkout"
if ! flock -n 9; then
    printf '%s\n' 'A Docker PostgreSQL test session is already running for this checkout.' >&2
    exit 1
fi

if previous=$(docker container inspect --format '{{.Id}} {{index .Config.Labels "goblin.postgres-test"}}' "$container_name" 2>/dev/null); then
    read -r previous_id previous_owner <<< "$previous"
    if [[ "$previous_owner" != "$checkout_key" ]]; then
        printf 'The container name %s is already in use.\n' "$container_name" >&2
        exit 1
    fi
    docker container rm -fv "$previous_id" >/dev/null
fi

postgres_image=$(awk '$1 == "image:" { print $2; exit }' deploy/postgres/postgres.yaml)
: "${postgres_image:?Missing PostgreSQL image in deploy/postgres/postgres.yaml}"
admin_password=$(openssl rand -hex 16)
app_password=$(openssl rand -hex 16)

container_id=
cleanup() {
    if [[ -n "$container_id" ]]; then
        docker container rm -fv "$container_id" >/dev/null
        printf 'Removed PostgreSQL test container %s.\n' "$container_name"
    fi
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

container_id=$(docker run --rm -d --name "$container_name" --label "goblin.postgres-test=$checkout_key" \
    -p 127.0.0.1::5432 --tmpfs /var/lib/postgresql \
    -e POSTGRES_USER=goblin_admin -e POSTGRES_DB=postgres -e "POSTGRES_PASSWORD=$admin_password" \
    "$postgres_image")

for ((attempt = 0; attempt < 30; attempt++)); do
    if docker exec "$container_id" pg_isready -q -t 1 -h 127.0.0.1 -U goblin_admin -d postgres; then
        break
    fi
    sleep 1
done
if (( attempt == 30 )); then
    printf '%s\n' 'The test PostgreSQL server did not become ready.' >&2
    docker logs --tail 40 "$container_id" >&2
    exit 1
fi

docker exec -i "$container_id" psql -Xq -v ON_ERROR_STOP=1 -U goblin_admin -d postgres \
    --set="app_password=$app_password" <<'SQL'
CREATE ROLE goblin_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD :'app_password';
SQL
address=$(docker port "$container_id" 5432/tcp)
port=${address##*:}
printf 'PostgreSQL test server %s is ready at %s.\n' "$container_name" "$address"

if (( $# == 0 )); then
    printf '%s\n' 'Type "exit" to remove the PostgreSQL test container and its databases.'
    set -- env 'PS1=(goblin-postgres) \w\$ ' bash --noprofile --norc -i
fi
GOBLIN_TEST_POSTGRES_ADMIN="Host=127.0.0.1;Port=$port;Database=postgres;Username=goblin_admin;Password=$admin_password" \
GOBLIN_TEST_POSTGRES_APP="Host=127.0.0.1;Port=$port;Database=postgres;Username=goblin_app;Password=$app_password" \
    "$@"
