#!/usr/bin/env bash
# Portable showcase build: single folder with API + built frontend (wwwroot).
# Run anywhere with .NET 11 SDK + Node, then copy publish/chessarena-portable/ anywhere.
# Usage:
#   ./publish-portable.sh                 # framework-dependent (needs .NET 11 runtime)
#   ./publish-portable.sh --self-contained  # includes runtime (bigger, works without .NET installed)
set -euo pipefail
cd "$(dirname "$0")"

echo "== Building frontend (same-origin API base) =="
(cd frontend && VITE_API_URL= npm run build)

echo "== Copying frontend into API wwwroot =="
rm -rf src/ChessArena.Api/wwwroot
mkdir -p src/ChessArena.Api/wwwroot
cp -r frontend/dist/. src/ChessArena.Api/wwwroot/

echo "== Publishing API =="
OUT="publish/chessarena-portable"
rm -rf "$OUT"
if [[ "${1:-}" == "--self-contained" ]]; then
  dotnet publish src/ChessArena.Api -c Release -o "$OUT" \
    -r "${RID:-linux-x64}" --self-contained true -p:PublishSingleFile=true
else
  dotnet publish src/ChessArena.Api -c Release -o "$OUT"
fi

cat > "$OUT/README.txt" <<'EOF'
ChessArena portable build
=========================
Run:   ./ChessArena.Api            (add --urls http://0.0.0.0:5125 to expose on LAN)
Open:  http://localhost:5125       (or http://<LAN-IP>:5125 from a phone on same Wi-Fi)
Data:  SQLite chessarena.db is created next to the executable on first run.
Auth:  set Auth__Secret env var for anything beyond local demo.
Bots:  Built-in engine always works. Docker/uploaded bots need a Docker daemon
       reachable by this process (DOCKER_HOST env, e.g. rootless socket).
EOF

echo "Done: $OUT"
echo "Run it with: (cd $OUT && ./ChessArena.Api)"
