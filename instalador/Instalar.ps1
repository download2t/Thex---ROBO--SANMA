# Instalador do Robô THEx (por usuário, sem precisar de administrador).
# Instale com o MESMO usuário do Windows que vai ficar logado no servidor:
# as credenciais (THEx e WebSanma) ficam no Gerenciador de Credenciais desse usuário.
param(
    [string]$Destino = "$env:LOCALAPPDATA\Programs\BotThex",
    [string]$Dados = '%LOCALAPPDATA%\BotThex',
    [switch]$SemAtalhos,
    [switch]$NaoIniciar
)
$ErrorActionPreference = 'Stop'
$aqui = Split-Path -Parent $MyInvocation.MyCommand.Path
function Passo($m) { Write-Host "-> $m" -ForegroundColor Cyan }

try {
    Write-Host "`n=== Instalando o Robô THEx ===`n"

    # 1. Fecha a bandeja desta instalação, se estiver aberta
    Get-Process BotThex.Tray, BotThex.Cli -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($Destino, [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { Passo "Fechando o robô aberto (PID $($_.Id))"; $_.CloseMainWindow() | Out-Null; Start-Sleep 2; if (-not $_.HasExited) { Stop-Process -Id $_.Id -Force } }
    # Driver do navegador (node.exe do Playwright) que tenha ficado preso de uma execução travada
    Get-Process node -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith((Join-Path $Destino '.playwright'), [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { Passo "Fechando o driver do navegador (PID $($_.Id))"; Stop-Process -Id $_.Id -Force }

    # 2. Copia os arquivos (mantém appsettings.Local.json de uma instalação anterior)
    $origem = Join-Path $aqui 'app'
    $tmp = $null
    if (-not (Test-Path $origem)) {
        $zip = Join-Path $aqui 'BotThex-app.zip'
        if (-not (Test-Path $zip)) { throw "Não achei a pasta 'app' nem 'BotThex-app.zip' ao lado do instalador." }
        Passo 'Extraindo arquivos'
        $tmp = Join-Path $env:TEMP ("BotThex-" + [guid]::NewGuid().ToString('N'))
        Expand-Archive $zip $tmp
        $origem = Join-Path $tmp 'app'
    }
    Passo "Copiando para $Destino"
    New-Item -ItemType Directory -Force $Destino | Out-Null
    robocopy $origem $Destino /MIR /XF appsettings.Local.json /XD dados /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Falha ao copiar os arquivos (robocopy $LASTEXITCODE)." }
    Copy-Item (Join-Path $aqui 'Desinstalar.ps1') $Destino -Force
    if ($tmp) { Remove-Item $tmp -Recurse -Force }

    # 3. Pastas deste computador (só na primeira instalação)
    $local = Join-Path $Destino 'appsettings.Local.json'
    if (-not (Test-Path $local)) {
        Passo "Dados do robô em $Dados"
        @{ PastaTrabalho = "$Dados\dados"; PastaLocal = "$Dados\entrada" } | ConvertTo-Json | Set-Content $local -Encoding utf8
    } else { Passo 'Configuração local anterior mantida' }

    # 4. Edge (o robô usa o Microsoft Edge para entrar no THEx)
    $edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ }
    if (-not $edge) { Write-Warning 'Microsoft Edge não encontrado. Instale o Edge neste servidor antes de executar o robô.' }

    # 5. Atalhos: Menu Iniciar + iniciar com o Windows + "Aplicativos instalados"
    $exe = Join-Path $Destino 'BotThex.Tray.exe'
    if (-not $SemAtalhos) {
        $sh = New-Object -ComObject WScript.Shell
        foreach ($pasta in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Startup'))) {
            $l = $sh.CreateShortcut((Join-Path $pasta 'Robô THEx.lnk'))
            $l.TargetPath = $exe; $l.WorkingDirectory = $Destino; $l.Description = 'Robô THEx — relatórios do TOTVS THEx para o WebSanma'; $l.Save()
        }
        Passo 'Atalhos criados (Menu Iniciar e inicialização do Windows)'
        $k = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\BotThex'
        New-Item $k -Force | Out-Null
        $ver = (Get-Item $exe).VersionInfo.ProductVersion
        @{ DisplayName = 'Robô THEx'; Publisher = 'Sanma Hotel'; DisplayVersion = "$ver"; InstallLocation = $Destino; DisplayIcon = $exe; NoModify = 1; NoRepair = 1
           UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$Destino\Desinstalar.ps1`"" }.GetEnumerator() |
            ForEach-Object { New-ItemProperty $k -Name $_.Key -Value $_.Value -Force | Out-Null }
    }

    if (-not $NaoIniciar) { Passo 'Abrindo o robô (ícone perto do relógio)'; Start-Process $exe -WorkingDirectory $Destino }

    Write-Host "`nInstalado. Próximos passos, pelo ícone do robô perto do relógio (clique direito):" -ForegroundColor Green
    Write-Host '  1. Configurar acesso ao THEx...      (usuário e senha do robô)'
    Write-Host '  2. Configurar envio ao WebSanma...   (endereço da API + chave, Testar conexão)'
    Write-Host '  3. Executar agora                    (primeiro teste completo)'
    Write-Host "`nO robô roda sozinho todo dia no horário configurado, enquanto este usuário estiver com a sessão aberta."
    Write-Host 'No servidor: feche a Área de Trabalho Remota pelo X (desconectar), NÃO use "Sair/Logoff".'
    $code = 0
} catch {
    Write-Host "`nERRO: $($_.Exception.Message)" -ForegroundColor Red
    $code = 1
}
if (-not $env:BOTTHEX_SEM_PAUSA) { Read-Host "`nPressione Enter para fechar" | Out-Null }
exit $code
