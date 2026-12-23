# Gera o APK numa pasta temporária, para conferir antes de publicar. Quem publica é o GitHub (.github/workflows/publicar-app.yml).
# Rode antes, uma vez: .\src\SextaFeira.Android\preparar.ps1
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
$out = (New-Item -ItemType Directory -Force (Join-Path ([IO.Path]::GetTempPath()) 'sexta-feira-apk')).FullName
Push-Location "$repo/src/SextaFeira.Web"
try { npm run build -- --outDir "$out/tela" --emptyOutDir } finally { Pop-Location }
if ($LASTEXITCODE) { exit $LASTEXITCODE }
# Os pacotes do NuGet já baixados neste computador são aproveitados.
$nuget = Join-Path $HOME '.nuget/packages'
$shared = if (Test-Path $nuget) { @('-v', "${nuget}:/nuget:ro", '-e', 'NUGET_PRONTO=/nuget') } else { @() }
docker run --rm @shared -v "${repo}:/repo:ro" -v "$out/tela:/tela:ro" -v "${out}:/saida" -v sexta-android-sdk:/sdk -v sexta-android-cache:/cache sexta-android bash /repo/src/SextaFeira.Android/ferramentas/gerar-apk.sh
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Write-Host "APK de teste: $out\SextaFeira.apk"
