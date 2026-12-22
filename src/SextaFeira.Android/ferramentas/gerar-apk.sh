#!/bin/bash
# Roda dentro do container: copia o código (para não misturar com a compilação do computador), monta o motor e gera o APK.
set -euo pipefail
[ -d /sdk/platforms/android-36 ] || { echo "Falta o kit do Android. Rode antes: .\\src\\SextaFeira.Android\\preparar.ps1"; exit 1; }
mkdir -p /trabalho && cd /repo && tar cf - --exclude=bin --exclude=obj --exclude=nativos src/SextaFeira.Domain src/SextaFeira.Application src/SextaFeira.Infrastructure src/SextaFeira.Android | tar xf - -C /trabalho
cd /trabalho/src/SextaFeira.Android
bash ferramentas/baixar-motor.sh "$PWD/nativos/arm64-v8a" /cache
CHAVE=/cache/teste.keystore # guardada: com outra chave, o celular recusa a atualização
[ -f $CHAVE ] || keytool -genkeypair -keystore $CHAVE -storepass android -keypass android -alias teste -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=Sexta-feira teste" 2>/dev/null
dotnet build -c Release --nologo -v minimal -p:AndroidSdkDirectory=/sdk -p:JavaSdkDirectory="$JAVA_HOME" -p:NuGetPackageRoot=/cache/nuget/ \
  -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=$CHAVE -p:AndroidSigningStorePass=android -p:AndroidSigningKeyAlias=teste -p:AndroidSigningKeyPass=android
APK=$(find bin -name '*-Signed.apk' | head -1)
/sdk/build-tools/36.0.0/apksigner verify --print-certs "$APK" | head -2
/sdk/build-tools/36.0.0/aapt2 dump badging "$APK" | grep -E "^(package|minSdk|sdkVersion|targetSdk|native-code|application:|uses-permission)"
mkdir -p /saida && cp "$APK" /saida/SextaFeira.apk && ls -lh /saida/SextaFeira.apk && sha256sum /saida/SextaFeira.apk
