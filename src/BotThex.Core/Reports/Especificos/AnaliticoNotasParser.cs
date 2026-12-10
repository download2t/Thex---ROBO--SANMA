using BotThex.Core.Pdf;
using BotThex.Core.Reports.Genericos;

namespace BotThex.Core.Reports.Especificos;

/// <summary>
/// Relatório Analítico de Notas. Um bloco por nota:
///   Cód. Reserva &lt;res&gt;  Responsável &lt;nome&gt;
///   Número da Nota &lt;num (quebra em 2 linhas)&gt;  Série  Tipo de Nota  RPS EF  RPS PMS  Status  Data de Emissão  Total
///   16 valores de pagamento · 13 valores de serviço
/// No fim: "Totalizador Analítico" (serviços, ponto de venda, recebimentos) e "Totalizador Sintético".
/// </summary>
public sealed class AnaliticoNotasParser : IReportParser
{
    public string ReportId => "analitico-notas";
    public int Versao => 1;

    public static readonly string[] Pagamentos =
    {
        "dinheiro", "cheque", "cartaoCredito", "cartaoDebito", "pixOnline", "deposito", "aFaturar", "voucher",
        "usoDaCasa", "cortesia", "debitoEmConta", "hotel", "transferenciaDeCredito", "devolucao", "perdas", "outrosPagamentos",
    };

    public static readonly string[] Servicos =
    {
        "diaria", "lavanderia", "eventos", "telecomunicacoes", "gorjeta", "breakdown", "transferenciaOutrosLancamentos",
        "iss", "taxaDeServico", "restaurante", "bares", "banquete", "desconto",
    };

    private static readonly string[] ServicosTotalizador =
        { "diaria", "lavanderia", "eventos", "telecomunicacoes", "gorjeta", "breakdown", "transferenciaOutrosLancamentos", "iss", "taxaDeServico" };
    private static readonly string[] PontoDeVenda = { "restaurante", "bares", "banquete" };
    private static readonly string[] Sintetico = { "servico", "pontoDeVenda", "taxaDeServico", "iss", "quantidade" };

    public ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null)
    {
        var pdf = PdfLayout.Read(filePath);
        var rows = PdfLayout.GroupRows(pdf.Words).Where(r => r.Words.Count > 0).ToList();
        var cab = CabecalhoThex.Ler(pdf, rows);
        if (!rows.Take(6).Any(r => r.Text.Contains("Analítico de Notas", StringComparison.OrdinalIgnoreCase)))
            throw new ReportFormatException("Não parece ser o Relatório Analítico de Notas.");

        var avisos = new List<string>();
        var notas = new List<Dictionary<string, object?>>();
        bool InicioBloco(PdfRow r) => r.Words.Count >= 3 && r.Words[0].Text == "Cód." && r.Words[1].Text == "Reserva";
        bool SoNumeros(PdfRow r) => r.Words.All(w => w.IsNumber);
        var iTotalizador = rows.FindIndex(r => r.Text.StartsWith("Totalizador"));
        if (iTotalizador < 0) iTotalizador = rows.Count;

        for (var i = 0; i < iTotalizador; i++)
        {
            if (!InicioBloco(rows[i])) continue;
            var fim = rows.FindIndex(i + 1, r => InicioBloco(r) || r.Text.StartsWith("Totalizador"));
            if (fim < 0) fim = rows.Count;
            var bloco = rows.Skip(i).Take(fim - i).ToList();
            i = fim - 1;

            var r1 = bloco[0].Words;
            var nota = new Dictionary<string, object?>
            {
                ["reserva"] = r1[2].Text,
                ["responsavel"] = Depois(r1, "Responsável"),
            };
            var r2 = bloco.FirstOrDefault(r => r.Words[0].Text == "Número")?.Words;
            if (r2 is not null)
            {
                var numero = Entre(r2, "da", "Série") ?? "";
                // A 2ª parte do número fica na linha "Nota <resto>"
                var cont = bloco.FirstOrDefault(r => r.Words[0].Text == "Nota" && r.Words.Count > 1);
                if (cont is not null) numero += string.Join("", cont.Words.Skip(1).Select(w => w.Text));
                nota["numero"] = numero.Length == 0 ? null : numero;
                nota["serie"] = Entre(r2, "Série", "Tipo");
                nota["tipo"] = Entre(r2, "Nota", "RPS");
                nota["rpsEf"] = Entre(r2, "EF", "RPS");
                nota["rpsPms"] = Entre(r2, "PMS", "Status");
                nota["status"] = Entre(r2, "Status", "Data");
                nota["dataEmissao"] = Entre(r2, "Emissão", "Total");
                nota["total"] = BrNumber.TryParse(Depois(r2, "Total") ?? "", out var t) ? t : null;
            }
            else avisos.Add($"Nota da reserva {nota["reserva"]}: linha 'Número da Nota' não encontrada.");

            var numericas = bloco.Where(SoNumeros).ToList();
            nota["pagamentos"] = Mapear(numericas.ElementAtOrDefault(0), Pagamentos, $"Nota {nota.GetValueOrDefault("numero") ?? nota["reserva"]} (pagamentos)", avisos);
            nota["servicos"] = Mapear(numericas.ElementAtOrDefault(1), Servicos, $"Nota {nota.GetValueOrDefault("numero") ?? nota["reserva"]} (serviços)", avisos);

            // Conferência: serviços somam o total. (Pagamentos NÃO: no THEx um pagamento pode cobrir mais que a nota.)
            if (nota.GetValueOrDefault("total") is decimal tot)
            {
                var s = ((Dictionary<string, decimal>)nota["servicos"]!).Values.Sum();
                if (Math.Abs(s - tot) > 0.05m) avisos.Add($"Nota {nota["numero"] ?? nota["reserva"]}: serviços ({s:N2}) ≠ total ({tot:N2}).");
            }
            notas.Add(nota);
        }

        // Totalizadores
        object? totalizador = null;
        if (iTotalizador < rows.Count)
        {
            var resto = rows.Skip(iTotalizador).ToList();
            var num = resto.Where(r => SoNumeros(r)).ToList();
            var totais = resto.Where(r => r.Words[0].Text == "Total" && r.Words.Count == 2 && r.Words[1].IsNumber)
                              .Select(r => BrNumber.Parse(r.Words[1].Text)).ToList();
            var sint = Mapear(num.ElementAtOrDefault(3), Sintetico, "Totalizador sintético", avisos);
            totalizador = new
            {
                Servicos = Mapear(num.ElementAtOrDefault(0), ServicosTotalizador, "Totalizador (serviços)", avisos),
                TotalServicos = totais.ElementAtOrDefault(0),
                PontoDeVenda = Mapear(num.ElementAtOrDefault(1), PontoDeVenda, "Totalizador (ponto de venda)", avisos),
                TotalPontoDeVenda = totais.ElementAtOrDefault(1),
                Recebimentos = Mapear(num.ElementAtOrDefault(2), Pagamentos, "Totalizador (recebimentos)", avisos),
                TotalRecebimentos = totais.ElementAtOrDefault(2),
                Sintetico = sint,
                TotalSintetico = totais.ElementAtOrDefault(3),
            };
            if (sint.TryGetValue("quantidade", out var q) && q != notas.Count)
                avisos.Add($"Totalizador informa {q:0} notas, o robô leu {notas.Count}.");
        }
        else if (notas.Count > 0) avisos.Add("Totalizador não encontrado.");

        return new ParsedReport
        {
            Relatorio = ReportId,
            Versao = Versao,
            DataReferencia = cab.Data ?? DataMaisFrequente(notas) ?? dataSolicitada ?? throw new ReportFormatException("Data do relatório não encontrada."),
            GeradoNoThexEm = cab.GeradoEm,
            Avisos = avisos,
            Dados = new
            {
                cab.Hotel,
                TotalNotas = notas.Count,
                PorStatus = notas.GroupBy(n => n.GetValueOrDefault("status") as string ?? "(vazio)")
                                 .Select(g => new { Status = g.Key, Quantidade = g.Count(), Total = g.Sum(n => n.GetValueOrDefault("total") is decimal d ? d : 0) }),
                Totalizador = totalizador,
                Notas = notas,
            },
        };
    }

    /// <summary>O relatório não traz data no cabeçalho: usa a data de emissão mais frequente das notas.</summary>
    private static DateOnly? DataMaisFrequente(List<Dictionary<string, object?>> notas) =>
        notas.Select(n => (n.GetValueOrDefault("dataEmissao") as string)?.Split(' ')[0])
             .Select(s => DateOnly.TryParseExact(s, "dd/MM/yyyy", out var d) ? d : (DateOnly?)null)
             .Where(d => d is not null).GroupBy(d => d).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

    /// <summary>Texto entre o rótulo inicial e o próximo rótulo final (na mesma linha).</summary>
    private static string? Entre(List<PdfWord> ws, string ini, string fim)
    {
        var a = ws.FindIndex(w => w.Text == ini);
        if (a < 0) return null;
        var b = ws.FindIndex(a + 1, w => w.Text == fim);
        if (b < 0) b = ws.Count;
        var t = string.Join(" ", ws.Skip(a + 1).Take(b - a - 1).Select(w => w.Text)).Trim();
        return t.Length == 0 ? null : t;
    }

    private static string? Depois(List<PdfWord> ws, string rotulo)
    {
        var a = ws.FindIndex(w => w.Text == rotulo);
        if (a < 0 || a + 1 >= ws.Count) return null;
        return string.Join(" ", ws.Skip(a + 1).Select(w => w.Text));
    }

    private static Dictionary<string, decimal> Mapear(PdfRow? r, string[] chaves, string nome, List<string> avisos)
    {
        var d = new Dictionary<string, decimal>();
        if (r is null) { avisos.Add($"{nome}: linha de valores não encontrada."); return d; }
        var v = r.Words.Select(w => BrNumber.Parse(w.Text)).ToList();
        if (v.Count != chaves.Length) avisos.Add($"{nome}: {v.Count} valores (esperado {chaves.Length}).");
        for (var k = 0; k < chaves.Length && k < v.Count; k++) d[chaves[k]] = v[k];
        return d;
    }
}
