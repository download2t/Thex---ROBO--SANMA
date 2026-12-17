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

As ações de cada seção ficam no menu lateral, logo abaixo de *Relatórios* e de *Acessos*. a execução automática, horário (padrão 06:00), quantos dias antes são os dados (padrão 1 = ontem), envio automático ou manual ao WebSanma, tentativas por relatório e quais relatórios entram na execução automática.
- **Execução automática**: liga/desliga direto pelo menu.
- **Executar agora**: execução padrão (relatórios marcados, dados de ontem).
- **Executar / enviar**: escolhe a data (ou um período, um dia de cada vez, até 31), os relatórios e a ação: *Baixar e enviar*, *Só baixar* ou *Só enviar (já baixados)*.

O que for mudado fica em `appsettings.Local.json` ao lado do programa (atualizar o robô não apaga).

Pelo console (servidor / Agendador de Tarefas):

```powershell
BotThex.Cli config                                   # mostra
BotThex.Cli config --horario 07:30 --automatico sim --dias 1 --envio auto --relatorios todos
BotThex.Cli run --data 10/12/2026 --ate 12/12/2026   # baixa (e envia) esses dias
BotThex.Cli run rds,caixa --data 10/12/2026 --sem-envio
BotThex.Cli enviar --data 10/12/2026                 # envia o que já foi baixado nesse dia
```

## Acessos ao Wi-Fi (vouchers UniFi)

A janela do robô tem um menu lateral: **Relatórios** (THEx → WebSanma) e **Acessos** (vouchers do hotspot do UDM Pro).

- **Hóspedes:** a cada `Acessos.IntervaloMinutos` (padrão 30) o robô baixa *Hóspedes na Casa* do THEx e, para cada hóspede (reserva + nome), cria **um voucher** no hotspot, sem limite de dispositivos. O relatório só lista quem já fez check-in, por isso a sincronização roda o dia todo.
  - **Remoção:** o voucher é apagado no **dia seguinte à partida** (sai dia 16 → apagado dia 17), e quem estiver conectado com ele cai.
  - **Saída antecipada:** quem some do relatório perde o acesso no dia seguinte ao dia em que a saída foi percebida.
  - **Prorrogação:** se a nova partida passar da validade do voucher, o robô gera um código novo.
  - **Proteção:** se o relatório vier vazio ou com menos de `ProtecaoQuedaPercentual`% dos hóspedes ativos, o robô não remove ninguém por ausência.
- **Funcionários:** o voucher vale `ValidadeFuncionarioDias` (padrão 365) ou até alguém clicar em *Desativar*. Há dois jeitos de cadastrar:
  - **Um por vez:** menu lateral *Acessos > Novo funcionário*, com nome e setor obrigatórios; função, CPF e matrícula são opcionais.
  - **Planilha:** menu lateral *Acessos > Importar planilha* (`.xlsx` ou `.csv`). As colunas são reconhecidas pelo cabeçalho, em qualquer ordem: Nome (obrigatória), Setor, Função, CPF/Documento, Matrícula e Id.
    - **CPF:** pode faltar.
    - **Outras colunas:** e-mail, admissão e afins são ignoradas.
    - **Prévia:** mostra quem é novo, quem já tem acesso, as linhas repetidas e as sem nome. Você desmarca quem não quer importar.
    - **Lista de vouchers:** depois da importação, *Salvar lista de vouchers* gera um CSV com nome, setor e código para entregar. Guarde em local restrito.
    - **Reimportar:** importar a planilha atualizada não duplica ninguém. O robô reconhece a pessoa pelo Id, pela matrícula, pelo CPF ou por nome + setor. Quem foi importado antes e saiu da planilha aparece como aviso, para desativar pelo painel.
    - **Modelo:** *Salvar modelo...* gera uma planilha em branco no formato certo.
- **Imprimir vouchers para entregar:** no painel *Acessos* há três jeitos.
  - **Uma pessoa:** selecione a linha e clique em *Imprimir...* (ou Ctrl+P).
  - **Várias pessoas:** marque as caixinhas das linhas (ou *Marcar todos*, que marca tudo o que o filtro mostra) e clique em *Imprimir N marcado(s)*. As marcações continuam valendo enquanto você busca e filtra. Sem nada marcado, imprime as linhas selecionadas (Ctrl ou Shift).
  - **Reserva ou setor inteiro:** selecione qualquer pessoa e clique em *Imprimir reserva* (para funcionários, *Imprimir setor*). Entram todos os ativos daquela reserva ou setor, mesmo os escondidos pelo filtro.
  - **Formatos:** folha A4 com 6 cartões para recortar, ou cupom de 80 mm (um por pessoa) para impressora térmica de recepção.
  - **Conteúdo do voucher:** logo, nome do hotel, nome da pessoa, UH e reserva (ou setor e função), código em destaque, nome da rede, validade e instruções em português e inglês. CPF não é impresso.
  - **Rede Wi-Fi:** o padrão é `SANMA`. Dá para mudar na própria tela de impressão; as opções ficam salvas.
  - **Atalhos:** também dá para imprimir logo depois de cadastrar um funcionário ou de importar a planilha.
  - **Histórico:** cada impressão fica registrada no histórico do acesso.
- **Identificação:** cada acesso tem uma identificação `primeiro.ultimo` (`ana.rodrigues`, `ana.rodrigues2`…).
  - **Nota no UniFi:** a nota do voucher leva o tipo, a reserva ou o setor e essa identificação.
  - **Conexões:** a cada `ColetarConexoesMinutos` (padrão 5) o robô registra quais dispositivos (MAC, IP, horários) usam cada voucher.
  - **Histórico:** criações, trocas e desativações ficam no histórico, com o usuário do Windows e o motivo.
- **Painel:**
  - **Busca:** nome, identificação, reserva, UH, voucher, documento ou setor.
  - **Filtros:** tipo, situação e "só conectados agora".
  - **Agrupamento:** por reserva (hóspedes) e por setor (funcionários).
  - **Selecionado:** mostra dispositivos e histórico, e tem os botões *Copiar voucher*, *Trocar voucher* e *Desativar*.

Configuração: menu lateral *Acessos > Configurar UniFi*.

### Sincronização (automática ou manual com PDF)

Menu lateral *Acessos > Sincronização*. Há dois caminhos para atualizar os vouchers dos hóspedes:

- **Automática (THEx):** o robô baixa o Hóspedes na Casa a cada N minutos. Liga, desliga e muda o intervalo aqui mesmo, e há o botão *Baixar do THEx e sincronizar agora*.
- **Manual (PDF):** para quando o download automático estiver com problema.
  1. No THEx, exporte o relatório Hóspedes na Casa em PDF.
  2. Arraste o arquivo para a área indicada, ou clique nela para escolher.
  3. Confira a prévia: data de geração, reservas, hóspedes e quantos vouchers serão criados, atualizados e removidos.
  4. Clique em *Aplicar sincronização*.

  O PDF não é copiado nem guardado.
  - **Só vale o relatório gerado hoje.** Com um PDF antigo, quem chegou depois pareceria ter saído e perderia o acesso. O robô recusa e explica.
  - **Aplicar o mesmo PDF de novo não duplica.**
  - **Histórico:** a sincronização manual fica registrada em nome de quem estava logado, com o nome do arquivo.

Se a sincronização automática falhar, o aviso da bandeja lembra do caminho manual.
### Histórico de vouchers

Menu lateral *Histórico*: painel para acompanhar se os acessos estão funcionando.

- **Período:** hoje, ontem, 7 ou 30 dias, este mês, mês passado ou datas livres. Filtro de hóspedes ou funcionários.
- **Indicadores:** entradas (vouchers criados), check-outs (apagados pelo robô no dia seguinte à partida), inativados à mão, saídas antecipadas, trocas de código, impressos, erros e ativos agora. Clicar num indicador filtra a lista.
- **Gráfico:** entradas × saídas por dia (por mês em períodos longos).
- **Movimentos:** quando, o quê, quem (hóspede ou funcionário, reserva ou setor) e **por quem**: `robô` para o que a sincronização fez sozinha, ou o usuário logado (com o usuário do Windows) para as ações manuais. Sincronizações ficam escondidas por padrão; marque *Mostrar sincronizações* para vê-las.
- **Sincronizações e falhas:** o resumo no topo mostra quantas rodaram, quantas falharam e a última.
- **Exportar:** *Exportar CSV* no menu lateral salva a lista filtrada. O arquivo tem nomes: guarde em local restrito.

### Login

A janela do robô e as ações do menu da bandeja pedem usuário e senha. Isso inclui abrir, executar, configurar e encerrar o robô.

- **Usuário de teste:** fixo no código, `admin` (senha combinada com a equipe). Não há banco de usuários ainda.
- **Senha no executável:** guardada como hash SHA-256, não em texto puro.
- **Lembrar a senha neste computador:** opção da tela de login. Fica no Gerenciador de Credenciais do Windows (alvo `BotThex:Login`), protegida pelo usuário do Windows. Na próxima vez os campos já vêm preenchidos e basta apertar Entrar. Para esquecer, desmarque a opção ao entrar.
- **Fim da sessão:** *Sair*, no rodapé do menu lateral, ou 15 minutos sem usar o computador. A janela fecha e o próximo acesso pede login.
- **Tentativas erradas:** 5 seguidas bloqueiam por 30 segundos.
- **Histórico:** login e logout ficam registrados.
- **Robô automático:** a execução agendada, a sincronização e a coleta de conexões continuam rodando sem login.

> Versão provisória para teste visual. Antes de produção: usuários em banco, senha forte com hash lento (PBKDF2/Argon2), perfis admin/gestor e política de bloqueio. Pede o endereço do UDM (`https://…`), a API key (UniFi Network > Configurações > Integrações; usa a API oficial `…/proxy/network/integration/v1`), o site e o intervalo. A API key fica no Gerenciador de Credenciais (alvo `BotThex:UniFi`).

LGPD: o registro (`dados\acessos\acessos.db`, SQLite) fica **só neste servidor** e nada disso vai ao WebSanma.
- **Campos guardados:** nome, reserva, UH, datas, voucher e, para funcionários, setor, função, matrícula, Id da planilha e CPF, quando informado.
- **Ficam de fora:** data de nascimento, e-mail e telefone que vêm no relatório. O PDF é apagado depois de lido.
- **Documento:** aparece mascarado no painel.
- **Guarda:** o histórico é apagado depois de `DiasManterHistorico` (padrão 365).

```powershell
BotThex.Cli unifi-config          # endereço + API key do UDM
BotThex.Cli unifi-testar          # confere a conexão
BotThex.Cli unifi-sondar          # campos que a API desta versão do UniFi devolve (sem valores)
BotThex.Cli acessos-simular       # baixa Hóspedes na Casa e mostra o que faria (não cria nada)
BotThex.Cli acessos-sincronizar   # baixa e cria/remove os vouchers
BotThex.Cli acessos-coletar       # registra os dispositivos conectados
BotThex.Cli funcionarios-previa colaboradores.xlsx     # o que seria importado (só contagens)
BotThex.Cli funcionarios-importar colaboradores.xlsx [--dias 365]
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