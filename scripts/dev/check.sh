#!/usr/bin/env bash
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
mode=${1:-all}
[[ $# -le 1 && $mode =~ ^(backend|frontend|product|all)$ ]] ||
    { echo 'Uso: scripts/dev/check.sh [backend|frontend|product|all]' >&2; exit 2; }
source scripts/dev/env.sh
umask 077
logs=$(mktemp -d /tmp/routecast-check-XXXXXXXX)
tests=src/RouteCast.Domain.Tests

group() (
    name=$1 filter=$2; shift 2
    start_test_database
    trap stop_test_database EXIT
    export ROUTECAST_TEST_SOCKET="$db_dir" ROUTECAST_SCALE=1
    SECONDS=0
    if dotnet test $tests -c Release --no-build --nologo --filter "$filter" --logger 'console;verbosity=detailed' "$@" >"$logs/$name.log" 2>&1 &&
        grep -q '^ *Passed: *[1-9]' "$logs/$name.log" && ! grep -q '^ *Skipped: *[1-9]' "$logs/$name.log"; then
        echo "ok     $name  $(grep -oE '^ *Passed: *[0-9]+' "$logs/$name.log" | tr -d ' ')  ${SECONDS}s"
    else
        echo "FALHA  $name"; grep -E '^\s+(Failed|Skipped) |Error Message' -A4 "$logs/$name.log" | head -40; tail -5 "$logs/$name.log"; exit 1
    fi
)
wait_all() { local failed=0; for job in "$@"; do wait "$job" || failed=1; done; return $failed; }

backend() {
    [[ $(dotnet --version) == 10.* ]] || { echo '.NET 10 ausente' >&2; exit 1; }
    dotnet build src/RouteCast.sln -c Release --nologo -v q -warnaserror
    local T=FullyQualifiedName jobs=()
    group unidade "$T!~Tests.Registry&$T!~Tests.Weather&$T!~ControlledLatency&$T!~CycleTests" \
        --collect 'Code Coverage;Format=cobertura' --results-directory "$logs/coverage" & jobs+=($!)
    group clima "$T~Tests.Weather" & jobs+=($!)
    group cadastros "$T~Tests.Registry&$T!~PlanningHttpLifecycle&$T!~OperationsHttpLifecycle" & jobs+=($!)
    group planejamento "$T~PlanningHttpLifecycle" & jobs+=($!)
    group viagens "$T~OperationsHttpLifecycle" & jobs+=($!)
    group latencia "$T~ControlledLatency" & jobs+=($!)
    local driver="$T~SubscriptionIsHired|$T~DriverFollows|$T~VehicleAndDriver"
    group motorista "$driver" & jobs+=($!)
    group ciclo "$T~CycleTests&$T!~LongestSupported&$T!~SubscriptionIsHired&$T!~DriverFollows&$T!~VehicleAndDriver" & jobs+=($!)
    wait_all "${jobs[@]}"
    python3 - "$logs/coverage" <<'PY'
import glob, sys, xml.etree.ElementTree as xml
report = xml.parse(glob.glob(sys.argv[1] + '/**/*.cobertura.xml', recursive=True)[0])
lines = {}
for c in report.iter('class'):
    if '/RouteCast.Domain/' in c.get('filename'):
        for line in c.find('lines'):
            key = c.get('filename'), line.get('number')
            lines[key] = lines.get(key, False) or line.get('hits') != '0'
share = 100 * sum(lines.values()) / len(lines)
print(f'ok     cobertura do domínio  {share:.1f}% de {len(lines)} linhas')
sys.exit(share < 70)
PY
    group desempenho "$T~LongestSupported"
}
frontend() {
    cd src/RouteCast.Web
    [[ -x node_modules/.bin/vite ]] || { echo 'Dependências do frontend ausentes. Execute npm ci --ignore-scripts.' >&2; exit 1; }
    npm run --silent lint && npm run --silent build >"$logs/web.log" 2>&1 || { cat "$logs/web.log"; exit 1; }
    echo 'ok     web  lint e build'
}
[[ $mode == frontend || $mode == product ]] || backend
[[ $mode == backend || $mode == product ]] || (frontend)
[[ $mode == backend || $mode == frontend ]] || scripts/dev/test-product.sh
git diff --check HEAD
rm -rf "$logs"
