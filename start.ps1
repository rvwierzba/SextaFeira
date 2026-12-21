<#
.SYNOPSIS
  Inicia a Sexta-Feira: compila o HUD (se necessário), sobe o núcleo e o reinicia quando ela se autoprograma.

.EXAMPLE
  ./start.ps1              # rede local liberada (celular/tablet podem usar o microfone)
  ./start.ps1 -LocalOnly   # só este computador
  ./start.ps1 -NoBrowser   # não abre a janela do HUD
  ./start.ps1 -FromDocker  # uma vez só: para o container e traz chaves, memória, conversas e modelos para cá
#>
param(
    [switch]$LocalOnly,
    [switch]$NoBrowser,
    [switch]$RebuildHud,
    [switch]$FromDocker,
    [string]$Container = 'sextafeira'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$web = Join-Path $root 'src/SextaFeira.Web'
$api = Join-Path $root 'src/SextaFeira.WebApi'
$wwwroot = Join-Path $api 'wwwroot/index.html'

function Test-Command($name) { $null -ne (Get-Command $name -ErrorAction SilentlyContinue) }

if (-not (Test-Command 'dotnet')) { throw 'Instale o .NET 10 SDK: https://dotnet.microsoft.com/download' }

if ($FromDocker) {
    docker container inspect $Container *> $null
    if ($LASTEXITCODE -ne 0) { throw "Não achei o container '$Container'. O Docker está aberto?" }
    docker stop $Container | Out-Null
    $data = Join-Path $root 'data'
    # O que já existia aqui é guardado, não apagado (menos os modelos, que são só downloads).
    $old = @(Get-ChildItem $data -Exclude 'models', 'backup-*' -ErrorAction SilentlyContinue)
    if ($old) {
        $backup = New-Item -ItemType Directory (Join-Path $data "backup-$(Get-Date -Format 'yyyyMMdd-HHmmss')")
        $old | Move-Item -Destination $backup
    }
    New-Item -ItemType Directory -Force $data | Out-Null
    docker cp "${Container}:/data/." $data
    if ($LASTEXITCODE -ne 0) { throw 'A cópia falhou. Nada foi apagado do Docker; para voltar a ele: docker compose up -d' }
    # Dentro do container, este computador tem outro nome.
    $settings = Join-Path $data 'settings.json'
    if (Test-Path $settings) { (Get-Content $settings -Raw).Replace('host.docker.internal', 'localhost') | Set-Content $settings -NoNewline }
    Write-Host '✓ Dados trazidos do Docker. O container ficou parado e o volume dele, intacto.' -ForegroundColor Green
}

if (Get-NetTCPConnection -State Listen -LocalPort 5000 -ErrorAction SilentlyContinue) {
    throw 'A porta 5000 já está em uso. Se a Sexta-Feira estiver no Docker, rode uma vez: ./start.ps1 -FromDocker'
}

# HUD: instala dependências e compila para wwwroot quando faltar ou quando pedido.
# Também recompila quando o código do HUD é mais novo que o build (ex.: depois de um git pull).
$newest = Get-ChildItem (Join-Path $web 'src'), (Join-Path $web 'package-lock.json') -Recurse -File | Sort-Object LastWriteTime | Select-Object -Last 1
$stale = (Test-Path $wwwroot) -and $newest.LastWriteTime -gt (Get-Item $wwwroot).LastWriteTime
if ($RebuildHud -or $stale -or -not (Test-Path $wwwroot)) {
    if (-not (Test-Command 'npm')) { throw 'Instale o Node.js (npm) para compilar o HUD: https://nodejs.org' }
    Push-Location $web
    try {
        npm install --no-fund --no-audit
        if ($LASTEXITCODE -ne 0) { throw 'npm install falhou.' }
        npm run build
        if ($LASTEXITCODE -ne 0) { throw 'O build do HUD falhou.' }
    } finally { Pop-Location }
}

$appArgs = @()
if ($LocalOnly) { $appArgs += '--ListenOnLan=false' }

# Abre o HUD quando o servidor responder. O Edge tem as vozes neurais gratuitas em português (Francisca, Thalita).
if (-not $NoBrowser) {
    $opener = Start-Job {
        foreach ($i in 1..90) {
            try { Invoke-WebRequest 'http://localhost:5000/' -UseBasicParsing -TimeoutSec 2 | Out-Null; break } catch { Start-Sleep 1 }
        }
        try { Start-Process 'msedge' '--app=http://localhost:5000' -ErrorAction Stop } catch { Start-Process 'http://localhost:5000' }
    }
}

# Código 42 = a assistente pediu para reiniciar depois de editar o próprio código (restart_myself).
do {
    Write-Host "`n▶ Iniciando a Sexta-Feira..." -ForegroundColor Cyan
    dotnet run --project $api -c Release -- @appArgs
    $code = $LASTEXITCODE
    if ($code -eq 42) { Write-Host '↻ Reiniciando para aplicar mudanças no código...' -ForegroundColor Yellow }
} while ($code -eq 42)
