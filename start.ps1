<#
.SYNOPSIS
  Inicia a Sexta-Feira: compila o HUD (se necessário), sobe o núcleo e o reinicia quando ela se autoprograma.

.EXAMPLE
  ./start.ps1              # rede local liberada (celular/tablet podem usar o microfone)
  ./start.ps1 -LocalOnly   # só este computador
  ./start.ps1 -NoBrowser   # não abre a janela do HUD
#>
param(
    [switch]$LocalOnly,
    [switch]$NoBrowser,
    [switch]$RebuildHud
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$web = Join-Path $root 'src/SextaFeira.Web'
$api = Join-Path $root 'src/SextaFeira.WebApi'
$wwwroot = Join-Path $api 'wwwroot/index.html'

function Test-Command($name) { $null -ne (Get-Command $name -ErrorAction SilentlyContinue) }

if (-not (Test-Command 'dotnet')) { throw 'Instale o .NET 10 SDK: https://dotnet.microsoft.com/download' }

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
