#!/bin/bash
# Mostra a licença do Android SDK e só baixa o kit se a pessoa aceitar. Fica no volume /sdk.
set -euo pipefail
CATALOGO=https://dl.google.com/android/repository
FERRAMENTAS=commandlinetools-linux-17093898_latest.zip
SHA1=004febf4fc1c08a429c3a8bb9811ce5b48c69652
PACOTES=("platform-tools" "platforms;android-36" "build-tools;36.0.0")

if [ -d /sdk/build-tools/36.0.0 ] && [ -d /sdk/platforms/android-36 ]; then echo "O kit do Android já está instalado."; exit 0; fi

echo "Buscando a licença no site do Google..."
curl -fsSL --compressed --retry 5 --connect-timeout 20 "$CATALOGO/repository2-3.xml" -o /tmp/catalogo.xml
sed -n '/<license id="android-sdk-license"/,/<\/license>/p' /tmp/catalogo.xml | sed 's/<[^>]*>//g; s/&quot;/"/g; s/&amp;/\&/g; s/&lt;/</g; s/&gt;/>/g' > /tmp/licenca.txt
[ -s /tmp/licenca.txt ] || { echo "Não consegui ler a licença."; exit 1; }
cat /tmp/licenca.txt
echo
echo "────────────────────────────────────────────────────────────"
echo "Acima está a licença do Android SDK, do Google (role para ler)."
echo "Também em https://developer.android.com/studio/terms"
echo "Se aceitar, serão baixados uns 310 MB do Google."
resposta=
while [ -z "$resposta" ]; do # Enter sem querer não conta como resposta
  read -r -p "Digite ACEITO para aceitar, ou NAO para cancelar, e tecle Enter: " resposta || break
done
[ "${resposta^^}" = "ACEITO" ] || { echo "Não aceita. Nada foi baixado."; exit 1; }

curl -fL --retry 5 --progress-bar "$CATALOGO/$FERRAMENTAS" -o /tmp/ferramentas.zip
echo "$SHA1  /tmp/ferramentas.zip" | sha1sum -c --quiet
rm -rf /sdk/cmdline-tools && mkdir -p /sdk/cmdline-tools
unzip -q /tmp/ferramentas.zip -d /sdk/cmdline-tools && mv /sdk/cmdline-tools/cmdline-tools /sdk/cmdline-tools/latest
# Os três pacotes usam a licença que a pessoa acabou de aceitar; o sdkmanager pergunta de novo.
( for _ in $(seq 20); do echo y; done ) | /sdk/cmdline-tools/latest/bin/sdkmanager --sdk_root=/sdk "${PACOTES[@]}" | grep -v '^\[' || true
[ -d /sdk/build-tools/36.0.0 ] && [ -d /sdk/platforms/android-36 ] || { echo "A instalação não terminou."; exit 1; }
echo "Pronto. Kit do Android instalado."
