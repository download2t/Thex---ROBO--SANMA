# Gera o instalador do Robô THEx em publish\:
#   BotThex-Setup.exe         instalador de um arquivo só (IExpress, nativo do Windows)
#   BotThex-Instalador.zip    mesma coisa em ZIP (extrair e rodar Instalar.cmd)
# Uso: powershell -ExecutionPolicy Bypass -File instalador\Gerar-Instalador.ps1
$ErrorActionPreference = 'Stop'
$raiz = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$pub = Join-Path $raiz 'publish'
$app = Join-Path $pub 'pacote\app'
$pacote = Join-Path $pub 'pacote'
Remove-Item $pub -Recurse -Force -ErrorAction SilentlyContinue

foreach ($p in 'BotThex.Cli', 'BotThex.Tray') {
    Write-Host "Publicando $p..."
    dotnet publish (Join-Path $raiz "src\$p") -c Release -r win-x64 --self-contained -o $app -v q
    if ($LASTEXITCODE) { throw "Falha ao publicar $p" }
}
Remove-Item (Join-Path $app 'appsettings.Local.json') -ErrorAction SilentlyContinue   # nunca leva a config da máquina de desenvolvimento
Get-ChildItem $app -Recurse -Include *.pdf, *.xls, *.xlsx, *.csv | ForEach-Object { throw "Arquivo de relatório no pacote: $($_.FullName)" }

# Scripts com BOM (o PowerShell 5.1 lê sem BOM como ANSI e estraga os acentos)
$bom = New-Object System.Text.UTF8Encoding $true
foreach ($s in 'Instalar.ps1', 'Desinstalar.ps1') {
    [IO.File]::WriteAllText((Join-Path $pacote $s), [IO.File]::ReadAllText((Join-Path $PSScriptRoot $s)), $bom)
}
Copy-Item (Join-Path $PSScriptRoot 'Instalar.cmd') $pacote

Write-Host 'Compactando...'
Compress-Archive -Path (Join-Path $pacote '*') -DestinationPath (Join-Path $pub 'BotThex-Instalador.zip') -CompressionLevel Optimal
Compress-Archive -Path $app -DestinationPath (Join-Path $pacote 'BotThex-app.zip') -CompressionLevel Optimal

# EXE autoextraível: leva o ZIP + scripts e roda o Instalar.ps1
$exe = Join-Path $pub 'BotThex-Setup.exe'
$sed = Join-Path $pub 'setup.sed'
@"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=0
HideExtractAnimation=0
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=
DisplayLicense=
FinishMessage=
TargetName=$exe
FriendlyName=Robô THEx - Instalador
AppLaunched=powershell.exe -NoProfile -ExecutionPolicy Bypass -File Instalar.ps1
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=
SourceFiles=SourceFiles
[Strings]
F1=BotThex-app.zip
F2=Instalar.ps1
F3=Desinstalar.ps1
[SourceFiles]
SourceFiles0=$pacote\
[SourceFiles0]
%F1%=
%F2%=
%F3%=
"@ | Set-Content $sed -Encoding Default
Write-Host 'Gerando BotThex-Setup.exe...'
Start-Process "$env:WINDIR\System32\iexpress.exe" -ArgumentList '/N', '/Q', $sed -Wait
if (-not (Test-Path $exe)) { throw 'O IExpress não gerou o EXE.' }
Remove-Item $sed, (Join-Path $pacote 'BotThex-app.zip')

Get-ChildItem $pub -File | ForEach-Object { '{0,-26} {1,6:N0} MB' -f $_.Name, ($_.Length / 1MB) }
