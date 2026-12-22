# Monta o ambiente do Android dentro do Docker. Mostra a licença do Google e só baixa o kit se você aceitar.
docker build -q --target kit -t sexta-android-kit "$PSScriptRoot/ferramentas"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
docker run -it --rm -v sexta-android-sdk:/sdk sexta-android-kit preparar-sdk
if ($LASTEXITCODE) { exit $LASTEXITCODE }
docker build -t sexta-android "$PSScriptRoot/ferramentas"
exit $LASTEXITCODE
