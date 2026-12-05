#!/bin/sh
set -eu

export DOTNET_BUNDLE_EXTRACT_BASE_DIR="${DOTNET_BUNDLE_EXTRACT_BASE_DIR:-/tmp/.net}"
mkdir -p "$DOTNET_BUNDLE_EXTRACT_BASE_DIR"

case "${Database__Provider:-SqlServer}" in
  SqlServer) exec /app/efbundle-sqlserver "$@" ;;
  PostgreSql) exec /app/efbundle-postgresql "$@" ;;
  *) echo "Database__Provider must be SqlServer or PostgreSql." >&2; exit 64 ;;
esac