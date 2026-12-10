using System.Text.RegularExpressions;
using BotThex.Core.Pdf;
using BotThex.Core.Reports.Genericos;

namespace BotThex.Core.Reports.Especificos;

/// <summary>
/// Relatório de Governança: foto do momento. Seções "&lt;Status UH&gt; &lt;Status Governança&gt;" (ex.: "Ocupado Sujo")
/// seguidas de uma grade de UHs: "[A][C][D][#] TIPO [*] NÚMERO" (+ às vezes uma letra solta na linha de baixo).
/// Legenda: * Compartilhado, # Day Use, C Check-out, D Vencimento, A Atribuída.
/// </summary>
public sealed class GovernancaParser : IReportParser
{
    public string ReportId => "governanca";
    public int Versao => 1;

    private static readonly Regex NumeroUh = new(@"^\d{3,5}$");
    private static readonly string[] StatusUh = { "Bloqueada", "Bloqueado", "Ocupado", "Ocupada", "Vago", "Vaga" };

    public sealed record Uh(string Numero, string Tipo, string StatusUh, string StatusGovernanca,
        bool Atribuida, bool CheckOut, bool Vencimento, bool Compartilhado, bool DayUse, List<string> OutrasMarcas);

    public ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null)
    {
        var pdf = PdfLayout.Read(filePath);
        var rows = PdfLayout.GroupRows(pdf.Words);
        var cab = CabecalhoThex.Ler(pdf, rows);
        if (!rows.Take(8).Any(r => r.Text.Contains("Relatório de Governança", StringComparison.OrdinalIgnoreCase)))
            throw new ReportFormatException("Não parece ser o Relatório de Governança.");

        var avisos = new List<string>();
        var uhs = new List<Uh>();
        string? status = null, gov = null;
        List<(double Ini, double Fim, List<string> Marcas)>? celulasLinhaAnterior = null;

        foreach (var r in rows)
        {
            if (r.Words.Count == 0) continue;
            var temNumero = r.Words.Any(w => NumeroUh.IsMatch(w.Text));

            // Cabeçalho de seção
            if (!temNumero && StatusUh.Contains(r.Words[0].Text))
            {
                status = Normalizar(r.Words[0].Text);
                gov = string.Join(" ", r.Words.Skip(1).Select(w => w.Text));
                celulasLinhaAnterior = null;
                continue;
            }
            if (status is null) continue; // ainda no topo (filtros, legenda)

            // Linha só com letras soltas (ex.: "W") → marca da célula da linha anterior
            if (!temNumero)
            {
                if (celulasLinhaAnterior is not null && r.Words.All(w => w.Text.Length <= 2))
                    foreach (var w in r.Words)
                        celulasLinhaAnterior.FirstOrDefault(c => w.Center > c.Ini && w.Center <= c.Fim).Marcas?.Add(w.Text);
                continue;
            }

            // Grade: cada célula termina no número da UH
            var celulas = new List<(double Ini, double Fim, List<string> Marcas)>();
            var ini = double.MinValue;
            var pendentes = new List<PdfWord>();
            foreach (var w in r.Words.OrderBy(w => w.Left))
            {
                if (!NumeroUh.IsMatch(w.Text)) { pendentes.Add(w); continue; }
                var marcas = new List<string>();
                var flags = pendentes.Where(p => p.Text.Length == 1 && p.Text != "*").Select(p => p.Text).ToHashSet();
                var tipo = string.Join(" ", pendentes.Where(p => p.Text.Length > 1).Select(p => p.Text));
                if (tipo.Length == 0) avisos.Add($"UH {w.Text} sem tipo.");
                uhs.Add(new Uh(w.Text, tipo, status, gov ?? "",
                    Atribuida: flags.Contains("A"), CheckOut: flags.Contains("C"), Vencimento: flags.Contains("D"),
                    Compartilhado: pendentes.Any(p => p.Text == "*"), DayUse: flags.Contains("#"),
                    OutrasMarcas: marcas));
                foreach (var f in flags.Except(new[] { "A", "C", "D", "#" })) marcas.Add(f);
                celulas.Add((ini, w.Right + 6, marcas));
                ini = w.Right + 6;
                pendentes.Clear();
            }
            celulasLinhaAnterior = celulas;
        }

        var dup = uhs.GroupBy(u => u.Numero).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dup.Count > 0) avisos.Add($"UHs repetidas: {string.Join(", ", dup)}.");

        return new ParsedReport
        {
            Relatorio = ReportId,
            Versao = Versao,
            DataReferencia = cab.Data ?? dataSolicitada ?? DateOnly.FromDateTime(DateTime.Today),
            GeradoNoThexEm = cab.GeradoEm,
            Avisos = avisos,
            Dados = new
            {
                cab.Hotel,
                Total = uhs.Count,
                PorStatus = uhs.GroupBy(u => u.StatusUh).Select(g => new { Status = g.Key, Quantidade = g.Count() }),
                PorSituacao = uhs.GroupBy(u => (u.StatusUh, u.StatusGovernanca))
                                 .Select(g => new { g.Key.StatusUh, g.Key.StatusGovernanca, Quantidade = g.Count() }),
                PorTipo = uhs.GroupBy(u => u.Tipo).Select(g => new { Tipo = g.Key, Quantidade = g.Count() }).OrderByDescending(x => x.Quantidade),
                Uhs = uhs.OrderBy(u => u.Numero),
            },
        };
    }

    private static string Normalizar(string s) => s switch
    {
        "Bloqueada" or "Bloqueado" => "Bloqueado",
        "Ocupada" or "Ocupado" => "Ocupado",
        _ => "Vago",
    };
}
