#!/usr/bin/env bash
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
source scripts/dev/env.sh
start_test_database
trap stop_test_database EXIT
dotnet build src/RouteCast.Api -c Release --nologo -v q
dotnet ef migrations has-pending-model-changes --project src/RouteCast.Api --configuration Release --no-build
dotnet ef migrations script --idempotent --project src/RouteCast.Api --configuration Release --no-build -o "$db_dir/migrate.sql" >/dev/null
for _ in 1 2; do
    psql -X -q -v ON_ERROR_STOP=1 -h "$db_dir" -d routecast_test -f "$db_dir/migrate.sql" >/dev/null 2>"$db_dir/err" ||
        { cat "$db_dir/err" >&2; exit 1; }
done
echo "ok     migrações  $(psql -X -h "$db_dir" -d routecast_test -Atc 'SELECT count(*) FROM "__EFMigrationsHistory"')"
