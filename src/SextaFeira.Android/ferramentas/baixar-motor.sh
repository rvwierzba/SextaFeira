#!/bin/bash
# Baixa o llama.cpp pronto para Android (licença MIT), confere e separa só o que o aplicativo usa.
# Uso: baixar-motor pasta-de-saída [pasta-de-cache]
set -euo pipefail
VERSAO=b13638
SHA256=84f62c8d6ff7a8c3431c2d61f17a0556246de9184261fdda1d55b7770abb3dc9
SAIDA=$1; CACHE=${2:-/tmp}; ARQUIVO=$CACHE/llama-$VERSAO-bin-android-arm64.tar.gz
[ -f "$ARQUIVO" ] || curl -fL --progress-bar -o "$ARQUIVO.part" "https://github.com/ggml-org/llama.cpp/releases/download/$VERSAO/llama-$VERSAO-bin-android-arm64.tar.gz"
[ -f "$ARQUIVO" ] || mv "$ARQUIVO.part" "$ARQUIVO"
echo "$SHA256  $ARQUIVO" | sha256sum -c --quiet
PASTA=$(mktemp -d); tar xzf "$ARQUIVO" -C "$PASTA"; mkdir -p "$SAIDA"; cd "$PASTA/llama-$VERSAO"
cp libllama-server-impl.so libllama-common.so libmtmd.so libllama.so libggml.so libggml-base.so libggml-cpu-android_*.so "$SAIDA/"
cp llama-server "$SAIDA/libllama_server_exec.so" # o Android só extrai arquivos lib*.so
STRIP=$(ls /usr/share/dotnet/packs/Microsoft.Android.Sdk.Linux/*/tools/binutils/bin/llvm-strip /usr/share/dotnet/packs/Microsoft.Android.Sdk.Linux/*/tools/Linux/binutils/bin/*strip 2>/dev/null | head -1 || true)
if [ -n "$STRIP" ]; then "$STRIP" --strip-unneeded "$SAIDA"/*.so; fi
rm -rf "$PASTA"
du -sh "$SAIDA" | cut -f1
