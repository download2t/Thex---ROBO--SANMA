namespace BotThex.Core.Reports;

/// <summary>Lê o arquivo exportado do THEx e devolve os dados já estruturados (o que vai para o WebSanma).</summary>
public interface IReportParser
{
    string ReportId { get; }
    /// <summary>Versão do formato de saída. Aumentar quando mudar a estrutura do JSON.</summary>
    int Versao { get; }
    /// <param name="dataSolicitada">Data pedida ao THEx — usada quando o relatório não traz data própria.</param>
    ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null);
}

public sealed class ParsedReport
{
    public required string Relatorio { get; init; }
    public required int Versao { get; init; }
    public required DateOnly DataReferencia { get; init; }
    public DateTime? GeradoNoThexEm { get; init; }
    public DateTime ColetadoEm { get; init; } = DateTime.Now;
    public List<string> Avisos { get; init; } = new();
    public required object Dados { get; init; }
}

/// <summary>Arquivo fora do formato esperado (layout mudou, relatório errado, vazio...). Conta como falha da tentativa.</summary>
public sealed class ReportFormatException(string message) : Exception(message);

public static class ReportParsers
{
    private static readonly System.Text.RegularExpressions.Regex Hora = new(@"^\d{2}:\d{2}(:\d{2})?$");
    private static readonly System.Text.RegularExpressions.Regex Moeda = new(@"^-?[\d.]+,\d{2}$");

    private static readonly Dictionary<string, IReportParser> All = new IReportParser[]
    {
        new Rds.RdsParser(),

        // Colunas (PdfTabela)
        new Genericos.PdfTabelaParser("estornos-descontos", "Estornos e Descontos",
            new Pdf.PdfTabelaConfig { Cabecalho = new[] { "Descrição", "Valor", "Hora" }, ColunaAncora = "hora", AncoraRegex = Hora }),
        new Genericos.PdfTabelaParser("pdvs", "Borderô",
            new Pdf.PdfTabelaConfig { Cabecalho = new[] { "Descrição", "Valor", "Hora" }, ColunaAncora = "hora", AncoraRegex = Hora }),
        new Genericos.PdfTabelaParser("exercicio-diario", "Resumo de Exercício Diário",
            new Pdf.PdfTabelaConfig { Cabecalho = new[] { "Grupo", "Descrição", "Bruto" }, ColunaAncora = "valorBruto", AncoraRegex = Moeda, ToleranciaLinha = 9,
                PalavrasTotal = new[] { "Total", "Subtotal" }, Parada = new[] { "Centro de Receita Valor" } }),

        // Listas Interativas (JSON da página)
        new Genericos.ListaInterativaParser("notas-emitidas"),
        new Genericos.ListaInterativaParser("caixa"),

        // Provisórios (texto) — leitor detalhado a fazer
        new Especificos.MudancaUhParser(),
        new Especificos.AnaliticoNotasParser(),
        new Especificos.SaldoContasParser("contas-avulsas"),
        new Especificos.SaldoContasParser("contas-pendentes"),
        new Especificos.SaldoContasParser("contingencia"),
        new Especificos.GovernancaParser(),

        // Acessos (Wi-Fi): não vai para o WebSanma
        new Especificos.HospedesCasaParser(),
    }.ToDictionary(p => p.ReportId, StringComparer.OrdinalIgnoreCase);

    public static IReportParser? Get(string reportId) => All.GetValueOrDefault(reportId);
    public static IEnumerable<string> Ids => All.Keys;
}
