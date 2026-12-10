using BotThex.Core.Pdf;
using BotThex.Core.Reports.Genericos;

namespace BotThex.Core.Reports.Especificos;

/// <summary>
/// Relatório de Mudança de UH: um bloco por mudança.
///   Hóspede &lt;nome&gt;            Cód. Reserva  Tipo UH   Número UH  Data &lt;dd/MM/yyyy&gt;
///   Dados de Origem   &lt;reserva&gt; &lt;tipo&gt;    &lt;uh&gt;      Hora &lt;HH:mm&gt;
///   Dados de Destino  &lt;reserva&gt; &lt;tipo&gt;    &lt;uh&gt;      Usuário &lt;nome&gt;
///   Motivo &lt;texto (pode quebrar linha)&gt;
/// </summary>
public sealed class MudancaUhParser : IReportParser
{
    public string ReportId => "mudancas-uh";
    public int Versao => 1;

    public sealed record Mudanca(string Hospede, string Reserva, string? Data, string? Hora, string? Usuario,
        string TipoUhOrigem, string UhOrigem, string TipoUhDestino, string UhDestino, bool MudouTipo, string? Motivo);

    public ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null)
    {
        var pdf = PdfLayout.Read(filePath);
        var rows = PdfLayout.GroupRows(pdf.Words);
        var cab = CabecalhoThex.Ler(pdf, rows);
        if (!rows.Take(6).Any(r => r.Text.Contains("Mudança de UH", StringComparison.OrdinalIgnoreCase)))
            throw new ReportFormatException("Não parece ser o Relatório de Mudança de UH.");

        // Colunas pela linha "Hóspede ... Cód. Reserva  Tipo UH  Número UH  Data"
        var head = rows.FirstOrDefault(r => r.Words.Count > 0 && r.Words[0].Text == "Hóspede");
        var mudancas = new List<Mudanca>();
        var avisos = new List<string>();
        if (head is null)
            return Montar(cab, dataSolicitada, mudancas, avisos);

        double X(string palavra, double padrao) => head.Words.FirstOrDefault(w => w.Text == palavra)?.Left ?? padrao;
        var xReserva = X("Cód.", 331);
        var xTipo = X("Tipo", 429);
        var xNumero = X("Número", 553);
        var xRotulo = head.Words.FirstOrDefault(w => w.Text == "Data")?.Left - 8 ?? 600;
        var xValor = head.Words.FirstOrDefault(w => w.Text == "Data") is { } d
            ? head.Words.Where(w => w.Left > d.Right).Select(w => w.Left).DefaultIfEmpty(638).Min() - 2 : 636;

        string Faixa(PdfRow r, double ini, double fim) =>
            string.Join(" ", r.Words.Where(w => w.Left >= ini - 2 && w.Left < fim - 2).Select(w => w.Text)).Trim();

        // Agrupa as linhas em blocos que começam por "Hóspede"
        var blocos = new List<List<PdfRow>>();
        foreach (var r in rows)
        {
            if (r.Words.Count == 0) continue;
            if (r.Words[0].Text == "Hóspede") blocos.Add(new() { r });
            else if (blocos.Count > 0) blocos[^1].Add(r);
        }

        foreach (var b in blocos)
        {
            var h = b[0];
            var origem = b.FirstOrDefault(r => r.Text.StartsWith("Dados de Origem"));
            var destino = b.FirstOrDefault(r => r.Text.StartsWith("Dados de Destino"));
            if (origem is null || destino is null)
            {
                avisos.Add($"Bloco incompleto na altura {h.Top:0} (sem origem/destino).");
                continue;
            }
            var iMotivo = b.FindIndex(r => r.Words[0].Text == "Motivo");
            string? motivo = null;
            if (iMotivo >= 0)
            {
                var partes = new List<string> { string.Join(" ", b[iMotivo].Words.Skip(1).Select(w => w.Text)) };
                partes.AddRange(b.Skip(iMotivo + 1).Select(r => r.Text)); // continuação do motivo
                motivo = string.Join(" ", partes.Where(p => p.Length > 0)).Trim();
                if (motivo.Length == 0) motivo = null;
            }

            var tipoO = Faixa(origem, xTipo, xNumero);
            var tipoD = Faixa(destino, xTipo, xNumero);
            string? Valor(PdfRow r) { var v = Faixa(r, xValor, double.MaxValue); return v.Length == 0 ? null : v; }
            mudancas.Add(new Mudanca(
                Hospede: Faixa(h, h.Words[0].Right + 1, xReserva),
                Reserva: Faixa(origem, xReserva, xTipo),
                Data: Valor(h),
                Hora: Valor(origem),
                Usuario: Valor(destino),
                TipoUhOrigem: tipoO,
                UhOrigem: Faixa(origem, xNumero, xRotulo),
                TipoUhDestino: tipoD,
                UhDestino: Faixa(destino, xNumero, xRotulo),
                MudouTipo: !string.Equals(tipoO, tipoD, StringComparison.OrdinalIgnoreCase),
                Motivo: motivo));
        }
        return Montar(cab, dataSolicitada, mudancas, avisos);
    }

    private ParsedReport Montar((string Hotel, string Titulo, DateOnly? Data, DateTime? GeradoEm) cab, DateOnly? dataSolicitada,
        List<Mudanca> mudancas, List<string> avisos)
    {
        var data = mudancas.Select(m => DateOnly.TryParseExact(m.Data, "dd/MM/yyyy", out var d) ? d : (DateOnly?)null)
                           .FirstOrDefault(d => d is not null) ?? cab.Data ?? dataSolicitada
                   ?? throw new ReportFormatException("Data do relatório não encontrada.");
        return new ParsedReport
        {
            Relatorio = ReportId,
            Versao = Versao,
            DataReferencia = data,
            GeradoNoThexEm = cab.GeradoEm,
            Avisos = avisos,
            Dados = new
            {
                cab.Hotel,
                Total = mudancas.Count,
                // A mesma mudança aparece uma vez por hóspede do quarto; "movimentos" conta reserva+origem+destino+hora únicos
                Movimentos = mudancas.Select(m => (m.Reserva, m.UhOrigem, m.UhDestino, m.Hora)).Distinct().Count(),
                PorMotivo = mudancas.GroupBy(m => m.Motivo ?? "(sem motivo)").Select(g => new { Motivo = g.Key, Quantidade = g.Count() }).OrderByDescending(x => x.Quantidade),
                Mudancas = mudancas,
            },
        };
    }
}
