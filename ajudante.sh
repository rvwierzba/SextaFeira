#!/usr/bin/env bash
# Abre o ajudante da Sexta-Feira no Linux ou macOS: o programa que roda no computador e chama o Claude ou o
# Antigravity para mexer no código.
#
#   ./ajudante.sh            # na primeira vez, libera este navegador
#   ./ajudante.sh --parear   # libera outro navegador ou aparelho
set -euo pipefail

root="$(cd "$(dirname "$0")" && pwd)"
app="$root/data/ajudante/app"
command -v dotnet >/dev/null || { echo "Instale o .NET 10 SDK: https://dotnet.microsoft.com/download" >&2; exit 1; }
# Roda de uma pasta à parte: o código do projeto pode mudar com ele aberto.
dotnet publish "$root/src/SextaFeira.Companion" -c Release -o "$app" --nologo -v q
exec dotnet "$app/SextaFeira.Companion.dll" --projeto "$root" "$@"
