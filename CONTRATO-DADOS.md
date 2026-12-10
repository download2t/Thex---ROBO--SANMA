# Contrato de dados — Robô THEx → WebSanma

Versão do documento: 2 (10/12/2026) — todos os 12 relatórios do THEx com formato definitivo (versão 1)

Este documento descreve **o que o robô envia** ao WebSanma e **como envia**. Serve de base para
criar, no WebSanma, a API que recebe os dados e a aba **Dashboard Thex**.

> **Dados reais para testar** (no PC de desenvolvimento, fora do Git):
> `D:\tmp\thex\work\saida\<aaaa-mm-dd>\<relatorio>.json` — exatamente o que será enviado.
> Contêm nomes de hóspedes: **não copiar para o repositório** nem para issues/chats públicos.

---

## 1. Como o robô envia

| Item | Definição |
|---|---|
| Endereço | `POST {URL do WebSanma}/api/thex/relatorios` |
| Teste de conexão | `GET {URL do WebSanma}/api/thex/relatorios/ping` com o mesmo `X-Api-Key` → `200` se a chave vale, `401` se não. Usado pelo botão "Testar conexão" da bandeja |
| Autenticação | Cabeçalho `X-Api-Key: <chave>` — chave exclusiva do robô, guardada no servidor do robô (Gerenciador de Credenciais do Windows, cadastrada pela bandeja) e no WebSanma (configuração/segredo, nunca no código). Só HTTPS |
| Corpo | `Content-Type: application/json; charset=utf-8` — **um relatório por requisição**, no formato do *envelope* (seção 2) |
| Frequência | 1x por dia (06:00), dados do **dia anterior** — 12 requisições por execução |
| Reenvio | O mesmo `relatorio` + `dataReferencia` pode chegar de novo (execução manual, correção). **O WebSanma deve substituir** o registro anterior (upsert), nunca duplicar |
| Respostas esperadas | `200`/`201` gravado · `400`/`422` dado inválido (robô marca como **recusado** e não repete) · `401`/`403` chave errada e `404` endereço errado (robô para de enviar e deixa tudo pendente até corrigir) · `5xx`/sem rede → fica **pendente** e é reenviado na próxima execução (até 7 dias) |
| Tamanho | Normalmente < 150 KB; o maior (PDVs) chega a ~650 KB. Aceitar pelo menos **5 MB** por requisição |
| Arquivo original | O robô **não envia PDF**; só os dados extraídos. O PDF é apagado no robô após a leitura |

Resposta sugerida em caso de sucesso:

```json
{ "ok": true, "relatorio": "rds", "dataReferencia": "2026-12-09", "substituiuAnterior": false }
```

---

## 2. Envelope (igual para todos os relatórios)

```json
{
  "relatorio": "rds",
  "versao": 1,
  "dataReferencia": "2026-12-09",
  "geradoNoThexEm": "2026-12-10T10:11:15",
  "coletadoEm": "2026-12-10T10:11:22.573-03:00",
  "avisos": [],
  "dados": { }
}
```

| Campo | Tipo | Descrição |
|---|---|---|
| `relatorio` | texto | Identificador do relatório (tabela da seção 3). Chave junto com `dataReferencia` |
| `versao` | inteiro | Versão do formato de `dados`. Muda quando a estrutura mudar. Hoje todos são `1` |
| `dataReferencia` | data `aaaa-mm-dd` | Dia a que os dados se referem (normalmente ontem) |
| `geradoNoThexEm` | data-hora (opcional) | Quando o THEx gerou o relatório (rodapé do PDF). Pode não vir |
| `coletadoEm` | data-hora com fuso | Quando o robô coletou |
| `avisos` | lista de textos | Problemas não fatais na leitura (ex.: soma não bate com o total). Mostrar no dashboard como alerta |
| `dados` | objeto | Conteúdo do relatório — formato depende de `relatorio` + `versao` (seção 4) |

**Recomendação para o backend:** guardar o envelope (colunas `relatorio`, `dataReferencia`, `versao`,
`coletadoEm`, `avisos`) e `dados` **como JSON** (coluna JSON/texto). Assim uma nova versão de um
relatório não quebra o banco; o dashboard lê o JSON conforme a `versao`.

### Convenções dos valores

- **Números** vêm como número JSON com ponto decimal (`-84032.88`), já convertidos do formato brasileiro.
- **Sinal igual ao THEx:** receitas/lançamentos aparecem **negativos** e pagamentos **positivos**
  (ex.: Diária `-84032.88`, Cartão de Crédito `104620.96`). Para exibir, usar o valor absoluto onde fizer sentido.
- **Datas dentro das linhas** (`data`, `dataEmissao`, `dataDoLancamento`) vêm **como texto, igual ao THEx**
  (`09/12/2026`, `09/12/26 - 01:59:42`). Só `dataReferencia`, `geradoNoThexEm`, `coletadoEm` e
  `previsaoOcupacao[].data` são ISO.
- Célula vazia no relatório → campo `null` ou ausente.
- Nomes de campo em camelCase, sem acento (`descricao`, `tipoUh`).

---

## 3. Relatórios

| `relatorio` | Nome | Setores (filtro) | Formato de `dados` | Situação |
|---|---|---|---|---|
| `rds` | Resumo Diário de Situação | Administrativo | 4.1 RDS | ✅ versão 1 |
| `exercicio-diario` | Resumo de Exercício Diário | Administrativo | 4.2 Tabela PDF | ✅ versão 1 |
| `estornos-descontos` | Estornos e Descontos | A&B, Administrativo | 4.2 Tabela PDF | ✅ versão 1 |
| `pdvs` | PDVs (Borderô de lançamentos) | A&B | 4.2 Tabela PDF | ✅ versão 1 |
| `notas-emitidas` | Notas emitidas (Lista Interativa "Notas") | Administrativo | 4.3 Lista interativa | ✅ versão 1 |
| `caixa` | Caixa (Lista Interativa "Borderô", só pagamentos) | Recepção, Administrativo | 4.3 Lista interativa | ✅ versão 1 |
| `mudancas-uh` | Mudanças de UH | Recepção, Governança | 4.4 Mudanças de UH | ✅ versão 1 |
| `analitico-notas` | Analítico de Notas | Administrativo | 4.5 Analítico de Notas | ✅ versão 1 |
| `contas-avulsas` | Saldo das Contas — tipo Avulsa | Recepção | 4.6 Saldo das Contas | ✅ versão 1 |
| `contas-pendentes` | Saldo das Contas — só pendentes | Recepção | 4.6 Saldo das Contas | ✅ versão 1 |
| `contingencia` | Saldo das Contas — status Check-in | Recepção | 4.6 Saldo das Contas | ✅ versão 1 |
| `governanca` | Governança (situação das UHs no momento) | Governança | 4.7 Governança | ✅ versão 1 |
| `nfse-emitidas` | NFS-e emitidas | Administrativo | — | ❌ fora do THEx (portal da Prefeitura de Foz do Iguaçu) |

Setores são só filtro de prioridade no dashboard — todos podem ver tudo.

`governanca` é uma "foto" do momento da coleta (não tem data própria); `dataReferencia` é a data pedida.

---

## 4. Formatos de `dados`

### 4.1 RDS (`rds`, versão 1)

```json
{
  "hotel": "SANMA HOTEL",
  "servicos":         { "linhas": [ LinhaRds ], "subtotal": LinhaRds },
  "alimentosBebidas": { "linhas": [ LinhaRds ], "subtotal": LinhaRds },
  "pagamentos":       { "linhas": [ LinhaRds ], "subtotal": LinhaRds },
  "estatisticas":     [ { "nome": "UH Ocupada", "chave": "uh_ocupada", "diario": 109, "mensal": 0, "anual": 0 } ],
  "previsaoOcupacao": [ { "data": "2026-12-10", "ocupacao": 103, "percentual": 88.03 } ]
}
```

`LinhaRds` (campos que não existem na seção vêm ausentes):

| Campo | Tipo | Exemplo |
|---|---|---|
| `nome` | texto | `"Diária"` |
| `chave` | texto estável (usar no código) | `"diaria"` |
| `totalBruto`, `desconto`, `estornos`, `ajuste`, `totalLiquido` | número | `-84032.88` |
| `percentual` | número (só pagamentos) | `81.77` |
| `mensal`, `anual` | número | `-735992.91` |

Chaves atuais:

- **servicos:** `diaria`, `breakdown_entrada`, `taxa_de_servico`, `iss`, `eventos`, `lavanderia`, `telecomunicacoes`, `outras`
- **alimentosBebidas:** `restaurante`, `room_service`, `cafe_da_manha`, `taxa_de_servico_pos`, `piscina`, `spa`, `bar`, `coffee_brack`, `breakdown_saida`
- **pagamentos:** `cartao_de_credito`, `transferencia_de_credito`, `debito`, `deposito`, `devolucao`, `dinheiro`, `faturar`, `voucher`
- **estatisticas:** `total_de_uh`, `uh_disponivel`, `uh_ocupada`, `uh_cortesia`, `uh_uso_da_casa`, `uh_day_use`, `no_show`, `uh_bloqueada`, `ocupacao_simples`, `ocupacao_dupla`, `ocupacao_tripla_ou_superior`, `adultos`, `criancas_tipo_1_2_3`, `pernoites`, `quantidade_de_entradas`, `quantidade_de_saidas`, `diaria_media`, `diaria_media_por_pernoites`, `revpar`, `revpar_total`, `all_inclusive`, `pensao_inteira`, `pensao_meia`, `pensao_cafe`, `pensao_nenhuma`

As chaves seguem os nomes do THEx; se o THEx criar uma linha nova, aparece uma chave nova — o dashboard
deve tolerar chaves desconhecidas (mostrar pelo `nome`).

Sugestões de indicadores: ocupação % (`uh_ocupada` / `total_de_uh`), diária média, RevPAR,
receita líquida por grupo, pagamentos por forma (com `percentual`), previsão de ocupação dos próximos 7 dias.

### 4.2 Tabela PDF (`exercicio-diario`, `estornos-descontos`, `pdvs`, versão 1)

```json
{
  "hotel": "SANMA HOTEL",
  "titulo": "Estornos e Descontos",
  "colunas": ["UH", "Tipo UH", "Reserva", "..."],
  "totalLinhas": 15,
  "totalGeral": 155.03,
  "grupos": [
    { "rotulo": "Total", "total": 36.00, "linhas": [ { "uh": "0717", "valor": 4.00, "...": "..." } ] }
  ]
}
```

- `colunas` = cabeçalho original do PDF; as chaves das linhas são essas colunas em camelCase sem acento.
- Cada **grupo** termina numa linha de total do PDF (`rotulo` = texto dessa linha, `total` = valor).
- `totalGeral` = linha "Total Geral" quando existe; senão soma dos totais dos grupos.

Campos das linhas por relatório:

| Relatório | Campos da linha | Observações |
|---|---|---|
| `exercicio-diario` | `grupo`, `descricao`, `valorBruto`, `estorno`, `desconto`, `valorLiquido`, `mensal`, `anual` | Grupos na ordem: "Subtotal Receitas", "Subtotal Taxas e Serviços", "Total Geral" (sem linhas — é o total das receitas), "Total" (**pagamentos**), "Subtotal Devoluções" |
| `estornos-descontos` | `uh`, `tipoUh`, `reserva`, `conta`, `codDeb`, `descricao`, `observacao`, `nota`, `valor`, `documento`, `data`, `hora`, `local`, `usuario` | `conta` = nome do titular da conta (dado pessoal) |
| `pdvs` | `codUh`, `tipoUh`, `codReserva`, `conta`, `codDeb`, `descricao`, `codUhOrigim`, `observacao`, `nNota`, `valor`, `documento`, `data`, `hora`, `usuario`, `designacao` | Um grupo por tipo de lançamento; o nome do grupo é a `descricao` das linhas (ex.: `RESTAURANTE`, `BAR`, `SPA`, `VISA CRÉDITO`). `designacao` = nome do hóspede (dado pessoal) |

### 4.3 Lista interativa (`notas-emitidas`, `caixa`, versão 1)

Vem das "Listas Interativas" do THEx (tabela da tela, não PDF).

```json
{
  "totalLinhas": 82,
  "tabelas": [
    { "grupo": "American Express", "titulo": "SANMA HOTEL Borderô | American Express ...",
      "colunas": ["Nome da conta", "UH", "..."], "totalLinhas": 2, "linhas": [ { "...": "..." } ] }
  ]
}
```

| Relatório | Tabelas | Campos da linha |
|---|---|---|
| `notas-emitidas` | 1 tabela (`grupo` vazio) | `status` (`Emitida`/`Erro`/`Pendente`), `uh`, `nomeDoDestinatario`, `nDaReserva`, `nomeDaConta`, `tipo` (`NFS-e`/`RPS`), `numero`, `serie`, `servico`, `rps`, `dataEmissao` (texto `09/12/26 - 01:59:42`), `taxaDeServico`, `iss`, `totalDePagamento`, `pontoDeVenda`, `desconto`, `total` |
| `caixa` | 1 tabela por forma de pagamento (`grupo` = `American Express`, `Deposito`, `Dinheiro`, `Elo`, `Faturar`, `Mastercard`, `Pix`, `Visa`...) | `nomeDaConta`, `uh`, `codDaReserva`, `nomeCompleto`, `lancamento`, `montante`, `numeroDoCheque`, `nsu`, `dataDoLancamento`, `nomeDoUsuario`, `tipoDePagamento` |

Sugestões: notas por status (alerta para `Erro`/`Pendente`), total emitido no dia; caixa por forma de pagamento e por usuário.

### 4.4 Mudanças de UH (`mudancas-uh`, versão 1)

```json
{
  "hotel": "SANMA HOTEL",
  "total": 6,
  "movimentos": 3,
  "porMotivo": [ { "motivo": "Quanto Com Problemas", "quantidade": 6 } ],
  "mudancas": [
    { "hospede": "…", "reserva": "ABC123XYZ-00001", "data": "09/12/2026", "hora": "15:27", "usuario": "…",
      "tipoUhOrigem": "Superior Casal + 1", "uhOrigem": "0118",
      "tipoUhDestino": "Superior Casal + 1", "uhDestino": "0214",
      "mudouTipo": false, "motivo": "Quanto Com Problemas" }
  ]
}
```

- O THEx lista **uma linha por hóspede**: um quarto com 2 hóspedes que mudou aparece 2 vezes.
  `total` = linhas; `movimentos` = mudanças reais (reserva + origem + destino + hora únicos). No dashboard, contar `movimentos`.
- `mudouTipo` = mudou de categoria (upgrade/downgrade).
- `hospede` e `usuario` são nomes de pessoas.

### 4.5 Analítico de Notas (`analitico-notas`, versão 1)

```json
{
  "hotel": "SANMA HOTEL",
  "totalNotas": 56,
  "porStatus": [ { "status": "Emitida", "quantidade": 55, "total": -73543.11 } ],
  "totalizador": {
    "servicos": { "diaria": -65776.53, "lavanderia": -268.00, "...": 0 },  "totalServicos": -73575.14,
    "pontoDeVenda": { "restaurante": 0, "bares": 0, "banquete": 0 },     "totalPontoDeVenda": 0,
    "recebimentos": { "dinheiro": 57.98, "cartaoCredito": 53692.44, "...": 0 }, "totalRecebimentos": 73844.31,
    "sintetico": { "servico": -66394.53, "pontoDeVenda": 0, "taxaDeServico": -7180.61, "iss": 0, "quantidade": 56 },
    "totalSintetico": -73575.14
  },
  "notas": [
    { "reserva": "DEF456UVW-00001", "responsavel": "…", "numero": "2026000000001", "serie": "F", "tipo": "NFS-e",
      "rpsEf": "60001", "rpsPms": "60001", "status": "Emitida", "dataEmissao": "09/12/2026 00:27", "total": -772.81,
      "pagamentos": { "dinheiro": 0, "aFaturar": 772.81, "...": 0 },
      "servicos": { "diaria": -702.55, "taxaDeServico": -70.26, "...": 0 } }
  ]
}
```

- `pagamentos` (16): `dinheiro`, `cheque`, `cartaoCredito`, `cartaoDebito`, `pixOnline`, `deposito`, `aFaturar`, `voucher`,
  `usoDaCasa`, `cortesia`, `debitoEmConta`, `hotel`, `transferenciaDeCredito`, `devolucao`, `perdas`, `outrosPagamentos`.
- `servicos` (13): `diaria`, `lavanderia`, `eventos`, `telecomunicacoes`, `gorjeta`, `breakdown`, `transferenciaOutrosLancamentos`,
  `iss`, `taxaDeServico`, `restaurante`, `bares`, `banquete`, `desconto`.
- A soma de `servicos` = `total` da nota (o robô confere). **Pagamentos podem ser maiores que a nota**
  (no próprio THEx, recebimentos 73.844,31 × serviços 73.575,14) — não tratar como erro.
- `numero` pode vir `null` em nota `Pendente` (sem número ainda).
- `responsavel` = hóspede ou empresa.

### 4.6 Saldo das Contas (`contas-avulsas`, `contas-pendentes`, `contingencia`, versão 1)

Mesmo relatório do THEx ("Saldo das Contas na Data") com filtros diferentes:
avulsas = tipo de conta Avulsa · pendentes = "Somente Conta Pendente" · contingência = status da reserva Check-in.

```json
{
  "hotel": "SANMA HOTEL",
  "totalContas": 167,
  "totalGeral": { "diaria": -93112.07, "restaurante": -16526.41, "...": 0, "saldo": -40117.49 },
  "porStatus":    [ { "status": "Check-In", "quantidade": 167, "saldo": -40117.49 } ],
  "porTipoConta": [ { "tipoConta": "Hóspede", "quantidade": 128, "saldo": 0 } ],
  "contas": [
    { "reserva": "GHI789RST-00001", "uh": "0211", "tipoConta": "Hóspede", "designacao": "…",
      "chegada": "08/12/2026", "partida": "13/12/2026", "segmento": "PARTICULAR CONSUMIDOR FINAL",
      "origem": "OMNIBEES", "status": "Check-In", "grupo": null,
      "diaria": 0, "restaurante": 0, "...": 0, "saldo": -8.00 }
  ]
}
```

- 17 valores por conta (e no `totalGeral`): `diaria`, `restaurante`, `bares`, `banquete`, `eventos`, `lavanderia`, `telefonia`,
  `diversos`, `adiantamentoExclBr`, `taxas`, `iss`, `totalServicos`, `totalProduto`, `creditoComDeposito`,
  `creditoSemDeposito`, `totalCreditos`, `saldo`.
- `saldo = totalServicos + totalProduto + totalCreditos` (o robô confere). Saldo **negativo = hóspede deve**; positivo = crédito a devolver.
- `totalGeral` é a soma das contas, conferida com a linha "Total Geral" do THEx.
- Contas avulsas não têm `reserva`, `uh` nem `partida` (vêm `null`).
- `designacao` = nome do hóspede/empresa.

### 4.7 Governança (`governanca`, versão 1)

Foto das UHs no momento da coleta (06:00).

```json
{
  "hotel": "SANMA HOTEL",
  "total": 117,
  "porStatus":   [ { "status": "Ocupado", "quantidade": 75 } ],
  "porSituacao": [ { "statusUh": "Ocupado", "statusGovernanca": "Sujo", "quantidade": 73 } ],
  "porTipo":     [ { "tipo": "SUPQ", "quantidade": 62 } ],
  "uhs": [
    { "numero": "0100", "tipo": "TSUP", "statusUh": "Ocupado", "statusGovernanca": "Sujo",
      "atribuida": false, "checkOut": false, "vencimento": true, "compartilhado": false, "dayUse": false,
      "outrasMarcas": [] }
  ]
}
```

- `statusUh`: `Ocupado`, `Vago`, `Bloqueado`. `statusGovernanca` (texto do THEx): `Sujo`, `Limpo`, `Liberado`, `Permanece`, `NQA`, `Não Perturbe`, `Manutenção`…
- Marcas (legenda do THEx): `atribuida` (A), `checkOut` (C), `vencimento` (D), `compartilhado` (*), `dayUse` (#).
  `outrasMarcas` guarda letras fora da legenda (ex.: `W`, significado a confirmar).
- `total` bate com `total_de_uh` do RDS (117).
## 5. Dados pessoais (LGPD)

Vários relatórios trazem nomes de hóspedes, titulares de conta e destinatários de nota
(`conta`, `designacao`, `nomeDoDestinatario`, `nomeDaConta`, `nomeCompleto`...).

- A aba Dashboard Thex deve exigir login e respeitar as permissões do WebSanma.
- Não registrar o corpo das requisições em logs.
- Definir por quanto tempo os dados ficam guardados (sugestão: indicadores para sempre; linhas com nomes por tempo limitado).

---

## 6. Checklist para o WebSanma

- [ ] Endpoint `POST /api/thex/relatorios` com `X-Api-Key`
- [ ] Validação do envelope (relatório conhecido, data válida, `dados` presente) → `400` se inválido
- [ ] Upsert por (`relatorio`, `dataReferencia`)
- [ ] Tabela com envelope + `dados` em JSON
- [ ] Aba **Dashboard Thex**: escolha da data, filtro por setor, cartões por relatório, avisos e "coletado em"
- [ ] Indicação de dia sem dados (robô não rodou / relatório falhou)
