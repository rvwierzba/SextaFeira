#!/bin/bash
# Roda dentro do container: copia o código (para não misturar com a compilação do computador), monta o motor e gera o APK.
set -euo pipefail
[ -d /sdk/platforms/android-36 ] || { echo "Falta o kit do Android. Rode antes: .\\src\\SextaFeira.Android\\preparar.ps1"; exit 1; }
mkdir -p /trabalho && cd /repo && tar cf - --exclude=bin --exclude=obj --exclude=nativos src/SextaFeira.Domain src/SextaFeira.Application src/SextaFeira.Infrastructure src/SextaFeira.Android | tar xf - -C /trabalho
mkdir -p /trabalho/src/SextaFeira.Android/tela && cd /tela && tar cf - . | tar xf - -C /trabalho/src/SextaFeira.Android/tela
cd /trabalho/src/SextaFeira.Android
bash ferramentas/baixar-motor.sh "$PWD/nativos/arm64-v8a" /cache
CHAVE=/cache/teste.keystore # guardada: com outra chave, o celular recusa a atualização
if [ -n "${CHAVE_ESPERADA:-}" ] && [ ! -f $CHAVE ]; then echo "Falta a chave de assinatura."; exit 1; fi
[ -f $CHAVE ] || keytool -genkeypair -keystore $CHAVE -storepass android -keypass android -alias teste -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=Sexta-feira teste" 2>/dev/null
dotnet build -c Release --nologo -v minimal -p:AndroidSdkDirectory=/sdk -p:JavaSdkDirectory="$JAVA_HOME" -p:NuGetPackageRoot=/cache/nuget/ \
  ${NUGET_PRONTO:+-p:RestoreAdditionalProjectFallbackFolders=$NUGET_PRONTO} \
  -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=$CHAVE -p:AndroidSigningStorePass=android -p:AndroidSigningKeyAlias=teste -p:AndroidSigningKeyPass=android
APK=$(find bin -name '*-Signed.apk' | head -1)
CERTIFICADO=$(/sdk/build-tools/36.0.0/apksigner verify --print-certs "$APK" | sed -n 's/.*SHA-256 digest: //p' | head -1)
echo "assinado por $CERTIFICADO"
[ -z "${CHAVE_ESPERADA:-}" ] || [ "$CERTIFICADO" = "$CHAVE_ESPERADA" ] || { echo "Chave diferente: os celulares recusariam esta atualização."; exit 1; }
/sdk/build-tools/36.0.0/aapt2 dump badging "$APK" | grep -E "^(package|minSdk|sdkVersion|targetSdk|native-code|application:|uses-permission)"
mkdir -p /saida && cp "$APK" /saida/SextaFeira.apk && ls -lh /saida/SextaFeira.apk && sha256sum /saida/SextaFeira.apk
