using BotThex.Core.Pdf;
using BotThex.Core.Reports.Genericos;

namespace BotThex.Core.Reports.Especificos;

/// <summary>
/// "Saldo das Contas na Data" — usado por contas-avulsas, contas-pendentes e contingencia (filtros diferentes no THEx).
/// Um bloco por conta:
///   Cód. Reserva | Cód. UH | Tipo de Conta | Designação | Chegada | Partida | Segmento | Origem | Status | Grupo
///   (linha de 17 rótulos)  Diária ... Saldo
///   (linha de 17 valores)
/// No fim: "Total Geral" com os 17 totais.
/// </summary>
public sealed class SaldoContasParser(string id) : IReportParser
{
    public string ReportId => id;
    public int Versao => 1;

    /// <summary>Ordem fixa das 17 colunas de valores do THEx.</summary>
    public static readonly string[] ColunasValor =
    {
        "diaria", "restaurante", "bares", "banquete", "eventos", "lavanderia", "telefonia", "diversos",
        "adiantamentoExclBr", "taxas", "iss", "totalServicos", "totalProduto",
        "creditoComDeposito", "creditoSemDeposito", "totalCreditos", "saldo",
    };

    // Colunas de identificação: (chave, palavra do cabeçalho, quanto antes do cabeçalho a coluna começa)
    private static readonly (string Chave, string Palavra, int Ocorrencia, double Folga)[] ColunasInfo =
    {
        ("reserva", "Cód.", 0, 999), ("uh", "Cód.", 1, 6), ("tipoConta", "Tipo", 0, 6), ("designacao", "Designação", 0, 6),
        ("chegada", "Chegada", 0, 6), ("partida", "Partida", 0, 8), ("segmento", "Segmento", 0, 22),
        ("origem", "Origem", 0, 12), ("status", "Status", 0, 8), ("grupo", "Grupo", 0, 4),
    };

    public ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null)
    {
        var pdf = PdfLayout.Read(filePath);
        var rows = PdfLayout.GroupRows(pdf.Words);
        var cab = CabecalhoThex.Ler(pdf, rows);
        if (!rows.Take(6).Any(r => r.Text.Contains("Saldo das Contas", StringComparison.OrdinalIgnoreCase)))
            throw new ReportFormatException("Não parece ser o relatório Saldo das Contas na Data.");

        var avisos = new List<string>();
        var contas = new List<Dictionary<string, object?>>();
        bool EhCabecalho(PdfRow r) => r.Words.Count > 3 && r.Words[0].Text == "Cód." && r.Text.Contains("Designação");
        bool EhRotulos(PdfRow r) => r.Words.Count > 0 && r.Words[0].Text == "Diária" && r.Text.Contains("Saldo");

        for (var i = 0; i < rows.Count; i++)
        {
            if (!EhCabecalho(rows[i])) continue;
            var head = rows[i];
            var iRot = rows.FindIndex(i + 1, EhRotulos);
            if (iRot < 0 || iRot + 1 >= rows.Count) { avisos.Add($"Conta sem linha de valores (altura {head.Top:0})."); continue; }
            var rot = rows[iRot];

            // Limites das colunas de identificação a partir do cabeçalho
            var inicios = new List<(string Chave, double Ini)>();
            foreach (var (chave, palavra, oc, folga) in ColunasInfo)
            {
                var w = head.Words.Where(x => x.Text == palavra).Skip(oc).FirstOrDefault();
                if (w is not null) inicios.Add((chave, chave == "reserva" ? double.MinValue : w.Left - folga));
            }
            string ColunaDe(PdfWord w) => inicios.Last(c => w.Left >= c.Ini).Chave;

            // Linhas de dados: entre o cabeçalho e a linha "Adiantamento" (que fica logo acima dos rótulos)
            var info = ColunasInfo.ToDictionary(c => c.Chave, _ => new List<PdfWord>());
            foreach (var r in rows.Skip(i + 1).Take(iRot - i - 1))
            {
                if (rot.Top - r.Top < 10 && r.Text.StartsWith("Adiantamento")) continue;
                foreach (var w in r.Words) info[ColunaDe(w)].Add(w);
            }
            var conta = new Dictionary<string, object?>();
            foreach (var (chave, ws) in info)
            {
                var t = string.Join(" ", ws.OrderBy(w => Math.Round(w.Bottom)).ThenBy(w => w.Left).Select(w => w.Text)).Trim();
                conta[chave] = t.Length == 0 ? null : t;
            }

            var numeros = rows[iRot + 1].Words.Where(w => w.IsNumber).ToList();
            var valores = numeros.Select(w => BrNumber.Parse(w.Text)).ToList();
            if (valores.Count != ColunasValor.Length)
                avisos.Add($"Conta {conta["reserva"] ?? conta["designacao"]}: {valores.Count} valores (esperado {ColunasValor.Length}).");
            for (var k = 0; k < ColunasValor.Length && k < valores.Count; k++) conta[ColunasValor[k]] = valores[k];
            Conferir(conta, $"Conta {conta["reserva"] ?? conta["designacao"]}", avisos);
            contas.Add(conta);
            i = iRot + 1;
        }

        // Total Geral: soma das contas (sempre completa) + conferência com a linha "Total Geral" do THEx.
        // A linha do THEx pode omitir colunas → associa cada número à coluna pela borda direita (valores alinhados à direita).
        var totalGeral = ColunasValor.ToDictionary(k => k, k => contas.Sum(c => c.GetValueOrDefault(k) is decimal d ? d : 0));
        var linhaTotal = rows.LastOrDefault(r => r.Text.StartsWith("Total Geral"));
        if (linhaTotal is not null)
        {
            // A linha do THEx vem deslocada e às vezes sem uma coluna: confere se os valores dela aparecem,
            // na mesma ordem, entre as 17 somas calculadas.
            var thex = linhaTotal.Words.Where(w => w.IsNumber).Select(w => BrNumber.Parse(w.Text)).ToList();
            var somas = ColunasValor.Select(k => totalGeral[k]).ToList();
            int j = 0;
            foreach (var v in somas) if (j < thex.Count && Math.Abs(thex[j] - v) <= 0.05m) j++;
            if (j < thex.Count)
                avisos.Add($"Total Geral do THEx não confere com a soma das contas (valor {thex[j]:N2} não encontrado na ordem).");
        }        else if (contas.Count > 0 && linhaTotal is null) avisos.Add("Linha 'Total Geral' não encontrada.");
        return new ParsedReport
        {
            Relatorio = id,
            Versao = Versao,
            DataReferencia = cab.Data ?? dataSolicitada ?? throw new ReportFormatException("Data do relatório não encontrada."),
            GeradoNoThexEm = cab.GeradoEm,
            Avisos = avisos,
            Dados = new
            {
                cab.Hotel,
                TotalContas = contas.Count,
                TotalGeral = totalGeral,
                PorStatus = contas.GroupBy(c => c["status"] as string ?? "(vazio)")
                                  .Select(g => new { Status = g.Key, Quantidade = g.Count(), Saldo = g.Sum(c => c.GetValueOrDefault("saldo") is decimal d ? d : 0) }),
                PorTipoConta = contas.GroupBy(c => c["tipoConta"] as string ?? "(vazio)")
                                     .Select(g => new { TipoConta = g.Key, Quantidade = g.Count(), Saldo = g.Sum(c => c.GetValueOrDefault("saldo") is decimal d ? d : 0) }),
                Contas = contas,
            },
        };
    }

    /// <summary>Saldo = Total Serviços + Total Produto + Total de Créditos.</summary>
    private static void Conferir(Dictionary<string, object?> c, string nome, List<string> avisos)
    {
        if (c.GetValueOrDefault("saldo") is not decimal saldo
            || c.GetValueOrDefault("totalServicos") is not decimal s
            || c.GetValueOrDefault("totalProduto") is not decimal p
            || c.GetValueOrDefault("totalCreditos") is not decimal cr) return;
        if (Math.Abs(s + p + cr - saldo) > 0.05m)
            avisos.Add($"{nome}: serviços + produto + créditos ({s + p + cr:N2}) difere do saldo ({saldo:N2}).");
    }
}
