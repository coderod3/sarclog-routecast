#!/usr/bin/env bash
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
source scripts/dev/env.sh
scenarios=("${@:-all}")
[[ ${scenarios[0]} == all ]] && scenarios=(full gaps budget connections driver)
for scenario in "${scenarios[@]}"; do
    [[ $scenario =~ ^(full|gaps|budget|connections|driver)$ ]] || { echo 'Uso: scripts/dev/test-product.sh [full|gaps|budget|connections|driver]' >&2; exit 2; }
done
(cd src/RouteCast.Web && npm run build:app >/dev/null)
dotnet build src/RouteCast.sln -c Release --nologo -v q
bin="$PWD/src/RouteCast.Domain.Tests/bin/Release/net10.0"
run() (
    scenario=$1 port=$2
    trap '[[ -z "${api:-}" ]] || { kill "$api" 2>/dev/null; wait "$api" 2>/dev/null; } || true; stop_test_database' EXIT
    start_test_database
    export ASPNETCORE_ENVIRONMENT=Development DOTNET_ENVIRONMENT=Development
    export ASPNETCORE_HOSTINGSTARTUPASSEMBLIES="RouteCast.Domain.Tests;RouteCast.Demo"
    export HereMaps__ApiKey=fixture VisualCrossing__ApiKey=fixture OpenAI__ApiKey="" Gemini__ApiKey=fixture
    export HereMaps__BaseUrl=https://router.hereapi.com/
    export App__WebRoot="$PWD/src/RouteCast.Web/dist-app" Logging__LogLevel__Default=Warning
    export ROUTECAST_BROWSER_SCENARIO="$scenario"
    if [[ $scenario == driver ]]; then
        eval "$(node -e '
            const { privateKey } = crypto.generateKeyPairSync("ec", { namedCurve: "P-256" }), k = privateKey.export({ format: "jwk" })
            const both = Buffer.concat([Buffer.from([4]), Buffer.from(k.x, "base64url"), Buffer.from(k.y, "base64url")]).toString("base64url")
            console.log("export Push__PublicKey=" + both + " Push__PrivateKey=" + k.d)')"
    fi
    [[ $scenario != budget ]] || export Quota__Weather__Records=0 Quota__AlternateWeather__Records=0
    cd src/RouteCast.Api
    dotnet exec --depsfile "$bin/RouteCast.Domain.Tests.deps.json" --runtimeconfig "$bin/RouteCast.Domain.Tests.runtimeconfig.json" \
        "$bin/RouteCast.Api.dll" --urls "http://127.0.0.1:$port" >"$db_dir/api.log" 2>&1 &
    api=$!
    for _ in {1..80}; do
        kill -0 "$api" 2>/dev/null || break
        if curl --noproxy '*' -fs "http://127.0.0.1:$port/health" >/dev/null; then ready=1; break; fi
        sleep .5
    done
    cd ../RouteCast.Web
    [[ -n "${ready:-}" ]] && node tests/browser.mjs "$scenario" "$port" && exit 0
    tail -20 "$db_dir/api.log" >&2
    exit 1
)
export Demo__Manager="$(openssl rand -hex 16)" Demo__Driver="$(openssl rand -hex 16)"
port=5193 jobs=() status=0
for scenario in "${scenarios[@]}"; do run "$scenario" "$port" & jobs+=($!); port=$((port + 1)); done
for job in "${jobs[@]}"; do wait "$job" || status=1; done
exit $status
