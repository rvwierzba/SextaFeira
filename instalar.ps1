<#
.SYNOPSIS
  Instala a Sexta-Feira do zero (ou atualiza): confere o que falta, sobe tudo no Docker, baixa os modelos e abre o ajudante.
  Pode rodar quantas vezes quiser: não apaga nada do que você já tem.

.EXAMPLE
  ./instalar.ps1
  ./instalar.ps1 -SemAjudante   # só o servidor, sem mexer neste computador
#>
param([switch]$SemAjudante)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
function Test-Tool($name) { [bool](Get-Command $name -ErrorAction SilentlyContinue) }

$missing = @()
if (-not (Test-Tool docker)) { $missing += 'Docker Desktop:  winget install Docker.DockerDesktop' }
if (-not $SemAjudante -and -not ((Test-Tool dotnet) -and ((dotnet --list-sdks) -match '^10\.'))) { $missing += '.NET 10 SDK:     winget install Microsoft.DotNet.SDK.10' }
if ($missing) {
    Write-Host 'Falta instalar (rode, abra outro terminal e volte aqui):' -ForegroundColor Yellow
    $missing | ForEach-Object { Write-Host "  $_" }
    exit 1
}
docker info *> $null
if ($LASTEXITCODE -ne 0) { Write-Host 'O Docker está instalado, mas fechado. Abra o Docker Desktop, espere ele ficar pronto e rode de novo.' -ForegroundColor Yellow; exit 1 }

if (-not (Test-Path .env)) { Copy-Item .env.example .env; Write-Host 'Criei o arquivo .env.' }

Write-Host '1 de 3: montando e ligando (na primeira vez leva alguns minutos)...'
docker compose up -d --build
if ($LASTEXITCODE -ne 0) { throw 'O Docker não conseguiu ligar a Sexta-Feira. A mensagem está acima.' }

if (docker compose ps --services | Select-String -Quiet '^ollama$') {
    $have = (docker exec sextafeira-ollama ollama list) -join "`n"
    if ($have -notmatch 'gemma4:e2b-voz' -or $have -notmatch 'embeddinggemma') {
        Write-Host '2 de 3: baixando o cérebro (4,5 GB, uma vez só)...'
        docker cp modelos.sh sextafeira-ollama:/tmp/modelos.sh
        docker exec sextafeira-ollama sh /tmp/modelos.sh
        if ($LASTEXITCODE -ne 0) { throw 'O download não terminou. Rode de novo: ele continua de onde parou.' }
    } else { Write-Host '2 de 3: o cérebro já está aqui.' }
} else { Write-Host '2 de 3: usando o Ollama ou a chave que você já configurou.' }

Write-Host '3 de 3: esperando ela acordar...'
$ready = $false
foreach ($i in 1..90) {
    try { Invoke-WebRequest http://localhost:5000/api/status -UseBasicParsing -TimeoutSec 3 | Out-Null; $ready = $true; break } catch { Start-Sleep 2 }
}
if (-not $ready) { throw 'Ela não respondeu em http://localhost:5000. Veja o motivo com: docker logs sextafeira' }

if ($SemAjudante) { Start-Process 'http://localhost:5000' }
else {
    $start = @()
    if ((Read-Host 'Abrir o ajudante sozinho sempre que o Windows ligar? (s/n)') -match '^\s*s') { $start = '-ComWindows' }
    Start-Process powershell.exe -ArgumentList (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-NoExit', '-File', "`"$PSScriptRoot\ajudante.ps1`"") + $start)
}
Write-Host ''
Write-Host 'Pronto. Ela abre no navegador em instantes.' -ForegroundColor Green
Write-Host 'Tem uma cópia de segurança? Clique em SERVIÇOS, depois em Cópia de segurança e em Restaurar uma cópia.'
