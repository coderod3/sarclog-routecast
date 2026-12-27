export DOTNET_CLI_TELEMETRY_OPTOUT=1
if [[ -x "$HOME/.local/share/routecast/dotnet10/dotnet" ]]; then
    export DOTNET_ROOT="$HOME/.local/share/routecast/dotnet10"
    export PATH="$DOTNET_ROOT:$PATH"
fi
export PATH="$HOME/.dotnet/tools:/usr/lib/postgresql/16/bin:$PATH"
if ! command -v npm >/dev/null || ! command -v node >/dev/null; then
    while IFS= read -r bin; do
        [[ -x "$bin/node" && -x "$bin/npm" ]] && { export PATH="$bin:$PATH"; break; }
    done < <(printf '%s\n' "${NVM_DIR:-$HOME/.nvm}"/versions/node/v*/bin | sort -Vr)
fi

start_test_database() {
    umask 077
    db_dir=$(mktemp -d /tmp/routecast-test-XXXXXXXX)
    initdb -D "$db_dir/db" --no-locale -E UTF8 --auth-local=trust --auth-host=reject >"$db_dir/init.log"
    pg_ctl -D "$db_dir/db" -l "$db_dir/server.log" -w start \
        -o "-k $db_dir -c listen_addresses='' -c fsync=off -c log_min_error_statement=panic -c log_error_verbosity=terse" >/dev/null
    createdb -h "$db_dir" routecast_test
    psql -X -q -h "$db_dir" -d routecast_test -c 'CREATE EXTENSION postgis'
    export ConnectionStrings__DefaultConnection="Host=$db_dir;Database=routecast_test;Username=$(id -un)"
    export Jwt__Key="$(openssl rand -base64 48)"
}
stop_test_database() {
    pg_ctl -D "$db_dir/db" -m immediate -w stop >/dev/null || true
    [[ "$db_dir" == /tmp/routecast-test-???????? ]] && rm -rf "$db_dir"
}
