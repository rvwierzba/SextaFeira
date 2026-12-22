#!/usr/bin/env bash
# Instala a Sexta-Feira do zero (ou atualiza) no Linux ou macOS: confere o que falta, sobe tudo no Docker, baixa os
# modelos e abre o ajudante. Pode rodar quantas vezes quiser: não apaga nada do que você já tem.
#
#   ./instalar.sh
#   ./instalar.sh --sem-ajudante   # só o servidor
set -euo pipefail
cd "$(dirname "$0")"
helper=1; [ "${1:-}" = "--sem-ajudante" ] && helper=0

command -v docker >/dev/null || { echo "Instale o Docker: https://docs.docker.com/get-docker/" >&2; exit 1; }
docker info >/dev/null 2>&1 || { echo "O Docker está fechado, ou o seu usuário não pode usá-lo. Abra e rode de novo." >&2; exit 1; }
if [ $helper = 1 ] && ! { command -v dotnet >/dev/null && dotnet --list-sdks | grep -q '^10\.'; }; then
  echo "Instale o .NET 10 SDK: https://dotnet.microsoft.com/download (ou rode com --sem-ajudante)" >&2; exit 1
fi
[ -f .env ] || { cp .env.example .env; echo "Criei o arquivo .env."; }

echo "1 de 3: montando e ligando (na primeira vez leva alguns minutos)..."
docker compose up -d --build

if docker compose ps --services | grep -qx ollama; then
  have="$(docker exec sextafeira-ollama ollama list)"
  if [[ "$have" != *gemma4:e2b-voz* || "$have" != *embeddinggemma* ]]; then
    echo "2 de 3: baixando o cérebro (4,5 GB, uma vez só)..."
    docker cp modelos.sh sextafeira-ollama:/tmp/modelos.sh
    docker exec sextafeira-ollama sh /tmp/modelos.sh || { echo "O download não terminou. Rode de novo: ele continua de onde parou." >&2; exit 1; }
  else echo "2 de 3: o cérebro já está aqui."; fi
else echo "2 de 3: usando o Ollama ou a chave que você já configurou."; fi

echo "3 de 3: esperando ela acordar..."
for i in $(seq 90); do
  curl -fsS -m 3 http://localhost:5000/api/status >/dev/null 2>&1 && break
  [ "$i" = 90 ] && { echo "Ela não respondeu em http://localhost:5000. Veja o motivo com: docker logs sextafeira" >&2; exit 1; }
  sleep 2
done
echo "Pronto: http://localhost:5000"
echo "Tem uma cópia de segurança? Clique em SERVIÇOS, depois em Cópia de segurança e em Restaurar uma cópia."
[ $helper = 1 ] && exec ./ajudante.sh
exit 0
