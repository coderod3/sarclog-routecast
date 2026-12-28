#!/usr/bin/env bash
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
target=${1:?Provide a new package directory}
mkdir "$target"
git ls-files -z --cached --others --exclude-standard -- global.json src/RouteCast.Api src/RouteCast.Domain |
  while IFS= read -r -d '' path; do
    [[ -f "$path" ]] || continue # Removed and not committed yet.
    case "$path" in
      *.cs|*.csproj|*.props|*.csv|global.json|src/RouteCast.Api/appsettings.json)
        cp --parents "$path" "$target" ;;
    esac
  done
cd "$target"
dotnet new sln --name RouteCast --format sln
dotnet sln RouteCast.sln add src/RouteCast.Api/RouteCast.Api.csproj src/RouteCast.Domain/RouteCast.Domain.csproj
