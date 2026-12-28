#!/usr/bin/env bash
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
umask 077
source scripts/dev/env.sh
if [[ ${1:-} == --login ]]; then
    file="$PWD/.routecast-local/manager"
    [[ -t 1 && -O "$file" && -f "$file" && ! -L "$file" && $(stat -c %a "$file") == 600 ]] ||
        { echo "Use um terminal local com credencial de gestor já criada." >&2; exit 1; }
    printf 'Login: gestor@routecast.invalid\nSegunda empresa: coop@routecast.invalid\nSenha das duas: %s\n' "$(cat "$file")"
    exit 0
fi

if ! command -v npm >/dev/null || ! command -v node >/dev/null; then
    echo "Node.js e npm ausentes do PATH. Ative o Node pelo NVM." >&2
    exit 1
fi
python3 - <<'PY'
import socket
with socket.socket() as s:
    s.setsockopt(socket.SOL_SOCKET,socket.SO_REUSEADDR,1)
    try: s.bind(('127.0.0.1',5187))
    except OSError: raise SystemExit('Porta 5187 ocupada. Verifique a instância do RouteCast já aberta.')
PY
state="$PWD/.routecast-local"
mkdir -p "$state"
[[ -O "$state" && ! -L "$state" && $(stat -c %a "$state") == 700 ]] || exit 1
exec 8>"$state/lock"
flock -n 8 || { echo "RouteCast já iniciado."; exit 1; }
for name in manager driver jwt; do
    [[ -f "$state/$name" ]] || openssl rand -hex 48 | cut -c "1-$([[ $name == jwt ]] && echo 96 || echo 28)" >"$state/$name"
    [[ -O "$state/$name" && ! -L "$state/$name" && $(stat -c %a "$state/$name") == 600 ]] || exit 1
done
if [[ ! -f "$state/push" ]]; then
    node -e '
        const { privateKey } = crypto.generateKeyPairSync("ec", { namedCurve: "P-256" }), key = privateKey.export({ format: "jwk" })
        const both = Buffer.concat([Buffer.from([4]), Buffer.from(key.x, "base64url"), Buffer.from(key.y, "base64url")]).toString("base64url")
        console.log(`export Push__PublicKey=${both} Push__PrivateKey=${key.d}`)' >"$state/push"
fi
if [[ ! -f "$state/postgres/PG_VERSION" ]]; then
    initdb -D "$state/postgres" --no-locale -E UTF8 --auth-local=trust --auth-host=reject >/dev/null
fi
[[ -O "$state/postgres" && ! -L "$state/postgres" && $(stat -c %a "$state/postgres") == 700 ]] || exit 1
(cd src/RouteCast.Web; [[ -x node_modules/.bin/vite ]] || npm ci --ignore-scripts; npm run build:app)
dotnet build src/RouteCast.Demo -c Release --nologo --disable-build-servers
dir=$(mktemp -d /tmp/routecast-test-XXXXXXXX)
cleanup() {
    if [[ -n "${api:-}" ]]; then kill -TERM "$api" 2>/dev/null || true; wait "$api" || true; fi
    if [[ -n "${started:-}" ]]; then pg_ctl -D "$state/postgres" -m fast -w stop >/dev/null; fi
    rmdir "$dir" 2>/dev/null || true
}
trap cleanup EXIT
trap 'exit 0' INT TERM
pg_ctl -D "$state/postgres" -l "$state/server.log" -o "-k $dir -c listen_addresses='' -c log_min_error_statement=panic -c log_error_verbosity=terse" -w start
started=1
if ! psql -X -h "$dir" -d postgres -Atc "SELECT 1 FROM pg_database WHERE datname='routecast_test'" | grep -qx 1; then
    createdb -h "$dir" routecast_test
fi
export DOTNET_ENVIRONMENT=Development ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__DefaultConnection="Host=$dir;Database=routecast_test;Username=$(id -un)"
export Demo__Manager="$(cat "$state/manager")" Demo__Driver="$(cat "$state/driver")" Jwt__Key="$(cat "$state/jwt")"
source "$state/push"
export ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=RouteCast.Demo App__WebRoot="$PWD/src/RouteCast.Web/dist-app"
export Logging__LogLevel__Default=Warning
[[ ${1:-} != --scheduler ]] || export Registry__Scheduler=true
bin="$PWD/src/RouteCast.Demo/bin/Release/net10.0"
cd src/RouteCast.Api
dotnet exec --depsfile "$bin/RouteCast.Demo.deps.json" --runtimeconfig "$bin/RouteCast.Api.runtimeconfig.json" \
    "$bin/RouteCast.Api.dll" --urls http://127.0.0.1:5187 &
api=$!
url=http://127.0.0.1:5187/app
for attempt in {1..90}; do
    kill -0 "$api" || exit 1
    if curl -sf --noproxy '*' "${url%/app}/health" >/dev/null; then
        printf '\nRouteCast pronto • %s\n' "$url"
        if [[ -t 1 ]]; then
            printf 'Gestor   gestor@routecast.invalid   %s\nSegunda empresa   coop@routecast.invalid   mesma senha do gestor\nMotorista   ana@routecast.invalid   %s\n' "$Demo__Manager" "$Demo__Driver"
        fi
        echo 'Ctrl+C encerra o servidor e preserva os dados locais.'
        wait "$api"
        exit
    fi
    sleep 1
done
echo 'A aplicação não ficou pronta em 90 segundos.' >&2
exit 1
