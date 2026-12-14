# Robô THEx → WebSanma

Programa Windows (bandeja) que entra no TOTVS THEx PMS como uma pessoa, baixa os relatórios diários,
extrai os dados e (fase seguinte) envia para a API do WebSanma. Roda separado do WebSanma.

## Estrutura

```
config/appsettings.json        Configuração (SEM senhas)
src/BotThex.Core/              Lógica: fila, tentativas, leitores de relatório, navegação THEx
  Config/                      BotConfig + CredentialStore (Gerenciador de Credenciais do Windows)
  Pdf/PdfLayout.cs             Leitura de PDF por coordenadas (palavras → linhas → colunas)
  Reports/<Relatorio>/         Um leitor (parser) + modelos por relatório
  Sources/                     De onde vêm os arquivos: PastaLocal (teste) ou ThexSource (Playwright/Edge)
  Runner/BotRunner.cs          Fila: N tentativas por relatório; se falhar vai pro fim da fila
  Output/JsonOutput.cs         Grava JSON em {PastaTrabalho}/saida/{data}/{relatorio}.json
src/BotThex.Tray/              App de bandeja (janela de passos, agenda diária, credenciais)
src/BotThex.Cli/               Linha de comando (testar leitor, rodar em servidor)
```

## Modos (`Fonte` no appsettings)

- `PastaLocal` — lê arquivos já exportados em `PastaLocal` (padrão `D:\tmp\thex`). Nunca apaga o arquivo.
- `Thex` — abre o Edge, faz login e baixa. O arquivo baixado é apagado depois de lido.

## Comandos

```powershell
dotnet build BotThex.slnx
dotnet run --project src/BotThex.Tray                                   # bandeja
dotnet run --project src/BotThex.Cli -- parse rds "D:\tmp\thex\RDS.pdf"  # testa o leitor
dotnet run --project src/BotThex.Cli -- run                              # executa a fila no console
dotnet run --project src/BotThex.Cli -- credenciais                      # grava usuário/senha do robô
```

## Dados enviados ao WebSanma

Formato, campos e regras de envio: [CONTRATO-DADOS.md](CONTRATO-DADOS.md).

- Configurar: bandeja > **Configurar envio ao WebSanma...** (endereço + chave, botão Testar conexão) ou `BotThex.Cli envio-config`.
- A cada execução o robô envia cada relatório logo depois de gravar. WebSanma fora do ar → fica pendente e é reenviado na próxima execução (até 7 dias), ou na hora por **Enviar dados pendentes agora** / `BotThex.Cli enviar`.
- Controle por arquivo: `saida\<data>\<relatorio>.envio.json` (enviado / pendente / recusado).

## Status dos relatórios

| Relatório | Onde no THEx | Navegação | Leitor |
|---|---|---|---|
| RDS | Relatórios > Resumo Diário de Situação | ✔ | ✔ |
| Exercício diário | Relatórios > Resumo de Exercício Diário | ✔ | ✔ |
| Estornos e descontos | Relatórios > Estornos e Descontos | ✔ | ✔ |
| PDVs | Relatórios > Borderô | ✔ | ✔ |
| Mudanças de UH | Relatórios > Mudança de UH | ✔ | ✔ |
| Analítico de notas | Relatórios > Analítico de Notas | ✔ | ✔ |
| Contas avulsas / pendentes / contingência | Relatórios > Saldo das Contas (3 filtros) | ✔ | ✔ |
| Governança | Relatórios > Governança | ✔ | ✔ |
| Notas emitidas | Listas Interativas > Notas | ✔ | ✔ |
| Caixa | Listas Interativas > Borderô (só pagamentos) | ✔ | ✔ |
| NFS-e emitidas | Portal da Prefeitura (fora do THEx) | — | — |

Teste guardando os PDFs baixados (dados de hóspedes — apagar depois): `dotnet run --project src/BotThex.Cli -- run [ids] --manter` → `work\brutos`.

## Segurança

- Senha do THEx: só no Gerenciador de Credenciais do Windows (alvo `BotThex:THEx`), por usuário do Windows.
  Em produção, grave as credenciais logado com a mesma conta que roda o robô.
- `.gitignore` bloqueia `*.pdf`, `*.xls*`, `*.csv`, `saida/`, `logs/`. Prints de falha ficam em `logs/` e são apagados após `DiasManterLogs`.

## Configurar e executar pela bandeja

Clique direito no ícone do robô (ou botões da janela de progresso):

- **Configurações...**: liga/desliga a execução automática, horário (padrão 06:00), quantos dias antes são os dados (padrão 1 = ontem), envio automático ou manual ao WebSanma, tentativas por relatório e quais relatórios entram na execução automática.
- **Execução automática**: liga/desliga direto pelo menu.
- **Executar agora**: execução padrão (relatórios marcados, dados de ontem).
- **Executar / enviar manualmente...**: escolhe a data (ou um período, um dia de cada vez, até 31), os relatórios e a ação: *Baixar e enviar*, *Só baixar* ou *Só enviar (já baixados)*.

O que for mudado fica em `appsettings.Local.json` ao lado do programa (atualizar o robô não apaga).

Pelo console (servidor / Agendador de Tarefas):

```powershell
BotThex.Cli config                                   # mostra
BotThex.Cli config --horario 07:30 --automatico sim --dias 1 --envio auto --relatorios todos
BotThex.Cli run --data 10/12/2026 --ate 12/12/2026   # baixa (e envia) esses dias
BotThex.Cli run rds,caixa --data 10/12/2026 --sem-envio
BotThex.Cli enviar --data 10/12/2026                 # envia o que já foi baixado nesse dia
```

## Instalar no servidor

Gerar o instalador (na máquina de desenvolvimento):

```powershell
powershell -ExecutionPolicy Bypass -File instalador\Gerar-Instalador.ps1
```

Sai em `publish\`: `BotThex-Setup.exe` (um arquivo só) e `BotThex-Instalador.zip` (alternativa: extrair e rodar `Instalar.cmd`). Já leva o .NET; o servidor só precisa do Microsoft Edge.

No servidor, **logado com o usuário que vai ficar com a sessão aberta**:

1. Rodar `BotThex-Setup.exe` (não precisa de administrador). Instala em `%LOCALAPPDATA%\Programs\BotThex`, dados em `%LOCALAPPDATA%\BotThex\dados`, atalho no Menu Iniciar e na inicialização do Windows.
2. Bandeja > **Configurar acesso ao THEx...** e **Configurar envio ao WebSanma...** (as credenciais são por usuário do Windows).
3. Bandeja > **Executar agora** para o primeiro teste.
4. Sair da Área de Trabalho Remota pelo **X (desconectar)**, nunca por "Sair". O robô agenda pela bandeja, então precisa da sessão aberta.

Atualizar: rodar o instalador novo por cima (mantém dados, credenciais e `appsettings.Local.json`). Desinstalar: "Aplicativos instalados" > Robô THEx.