# Desinstala o Robô THEx deste usuário. Por padrão MANTÉM os dados e as credenciais.
param([switch]$ApagarTudo)
$ErrorActionPreference = 'Continue'
$destino = Split-Path -Parent $MyInvocation.MyCommand.Path
Write-Host "`n=== Desinstalando o Robô THEx ===`n"

Get-Process BotThex.Tray, BotThex.Cli -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($destino, [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object { Stop-Process -Id $_.Id -Force }

# Lê a pasta de dados antes de apagar o programa
$dados = $null
$local = Join-Path $destino 'appsettings.Local.json'
if (Test-Path $local) { $dados = Split-Path -Parent ([Environment]::ExpandEnvironmentVariables((Get-Content $local -Raw | ConvertFrom-Json).PastaTrabalho)) }

foreach ($pasta in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Startup'))) {
    Remove-Item (Join-Path $pasta 'Robô THEx.lnk') -ErrorAction SilentlyContinue
}
Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\BotThex' -Recurse -ErrorAction SilentlyContinue

if (-not $ApagarTudo) {
    $r = Read-Host 'Apagar também os dados extraídos e as credenciais (THEx e WebSanma) deste usuário? (s/N)'
    $ApagarTudo = $r -match '^[sS]'
}
if ($ApagarTudo) {
    if ($dados -and (Test-Path $dados)) { Remove-Item $dados -Recurse -Force; Write-Host "Dados apagados: $dados" }
    cmdkey /delete:BotThex:THEx | Out-Null; cmdkey /delete:BotThex:WebSanma | Out-Null
    Write-Host 'Credenciais apagadas.'
} elseif ($dados) { Write-Host "Dados mantidos em $dados (credenciais mantidas no Gerenciador de Credenciais)." }

# O próprio script está dentro da pasta: apaga a pasta depois de sair
Start-Process cmd.exe -ArgumentList "/c timeout /t 2 /nobreak >nul & rmdir /s /q `"$destino`"" -WindowStyle Hidden
Write-Host "`nRobô THEx desinstalado."
if (-not $env:BOTTHEX_SEM_PAUSA) { Read-Host 'Pressione Enter para fechar' | Out-Null }
