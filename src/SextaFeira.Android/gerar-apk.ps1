# Gera data/apk/SextaFeira.apk. Rode antes, uma vez: .\src\SextaFeira.Android\preparar.ps1
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
Push-Location "$repo/src/SextaFeira.Web"
try { npm run build -- --outDir "$repo/data/apk/tela" } finally { Pop-Location }
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$out = New-Item -ItemType Directory -Force "$repo/data/apk"
docker run --rm -v "${repo}:/repo:ro" -v "$repo/data/apk/tela:/tela:ro" -v "$($out.FullName):/saida" -v sexta-android-sdk:/sdk -v sexta-android-cache:/cache sexta-android bash /repo/src/SextaFeira.Android/ferramentas/gerar-apk.sh
exit $LASTEXITCODE
