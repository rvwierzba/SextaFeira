<#
.SYNOPSIS
  Abre o ajudante da Sexta-Feira: o programa que roda no seu computador e chama o Claude ou o Antigravity para mexer no código.

.EXAMPLE
  ./ajudante.ps1             # abre o ajudante (na primeira vez, libera este navegador)
  ./ajudante.ps1 -Parear     # libera outro navegador ou aparelho
  ./ajudante.ps1 -ComWindows # abre sozinho, minimizado, sempre que você entrar no Windows
  ./ajudante.ps1 -SemWindows # desfaz a opção acima
#>
param([switch]$Parear, [switch]$ComWindows, [switch]$SemWindows, [string]$Servidor = 'http://localhost:5000')

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$app = Join-Path $root 'data/ajudante/app'
$shortcut = Join-Path ([Environment]::GetFolderPath('Startup')) 'Sexta-Feira - ajudante.lnk'

if ($SemWindows) { if (Test-Path $shortcut) { Remove-Item $shortcut }; Write-Host 'O ajudante não abre mais com o Windows.'; return }
if ($ComWindows) {
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
    $link.TargetPath = 'powershell.exe'
    $link.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Servidor $Servidor"
    $link.WorkingDirectory = $root
    $link.WindowStyle = 7
    $link.Save()
    Write-Host 'Pronto: o ajudante vai abrir sozinho, minimizado, quando você entrar no Windows.'
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Instale o .NET 10 SDK: https://dotnet.microsoft.com/download' }
# Roda de uma pasta à parte: o código do projeto pode mudar com ele aberto.
dotnet publish (Join-Path $root 'src/SextaFeira.Companion') -c Release -o $app --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'O ajudante não compilou. Se ele já estiver aberto, feche-o antes.' }
$options = @('--projeto', $root, '--servidor', $Servidor)
if ($Parear) { $options += '--parear' }
dotnet (Join-Path $app 'SextaFeira.Companion.dll') @options
