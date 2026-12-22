# Ambiente que gera o APK, sem instalar nada no computador além do Docker.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS java
RUN apt-get update && apt-get install -y --no-install-recommends openjdk-21-jdk-headless unzip less && rm -rf /var/lib/apt/lists/*

# Só mostra a licença e baixa o kit do Google.
FROM java AS kit
COPY preparar-sdk.sh /usr/local/bin/preparar-sdk
RUN sed -i 's/\r$//' /usr/local/bin/preparar-sdk && chmod +x /usr/local/bin/preparar-sdk
ENV JAVA_HOME=/usr/lib/jvm/java-21-openjdk-amd64

FROM java
RUN dotnet workload install android --skip-manifest-update
ENV JAVA_HOME=/usr/lib/jvm/java-21-openjdk-amd64 ANDROID_HOME=/sdk DOTNET_CLI_TELEMETRY_OPTOUT=1
