using System.Text.Json;
using System.Text.RegularExpressions;
using BotThex.Core.Pdf;

namespace BotThex.Core.Reports.Genericos;

/// <summary>Cabeçalho comum dos PDFs do THEx: hotel, título, data de referência, data de geração.</summary>
public static class CabecalhoThex
{
    private static readonly Regex[] PadroesData =
    {
        new(@"Per[ií]odo de:?\s*(\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase),
        new(@"Data Selecionada:?\s*(\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase),
        new(@"Filtrado por\s*(\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase),
        new(@"Situa[çc][ãa]o\s*-\s*(\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase),
    };

    public static (string Hotel, string Titulo, DateOnly? Data, DateTime? GeradoEm) Ler(PdfContent pdf, List<PdfRow> rows)
    {
        var topo = rows.Take(8).ToList();
        var hotel = topo.FirstOrDefault(r => r.Text.Contains("HOTEL", StringComparison.OrdinalIgnoreCase))?.Text ?? "";
        var titulo = topo.Where(r => r.Text != hotel && !r.Text.StartsWith("Filtros") && !Regex.IsMatch(r.Text, @"\d{2}/\d{2}/\d{4}"))
                         .Select(r => r.Text).FirstOrDefault() ?? "";
        DateOnly? data = null;
        foreach (var r in topo)
            foreach (var p in PadroesData)
                if (data is null && p.Match(r.Text) is { Success: true } m && DateOnly.TryParseExact(m.Groups[1].Value, "dd/MM/yyyy", out var d))
                    data = d;
        var gerado = pdf.FooterRows.Select(f => Text.FindLongDateTime(f.Text)).FirstOrDefault(d => d is not null);
        return (hotel, titulo, data, gerado);
    }
}

/// <summary>Relatórios em colunas (ver <see cref="PdfTabela"/>).</summary>
public sealed class PdfTabelaParser(string id, string tituloEsperado, PdfTabelaConfig cfg) : IReportParser
{
    public string ReportId => id;
    public int Versao => 1;

    public ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null)
    {
        var pdf = PdfLayout.Read(filePath);
        var rows = PdfLayout.GroupRows(pdf.Words);
        var cab = CabecalhoThex.Ler(pdf, rows);
        if (!rows.Take(10).Any(r => r.Text.Contains(tituloEsperado, StringComparison.OrdinalIgnoreCase)))
            throw new ReportFormatException($"Não parece ser '{tituloEsperado}' (título não encontrado).");

        var avisos = new List<string>();
        var tabela = PdfTabela.Ler(pdf, cfg);
        if (tabela.Colunas.Count == 0) avisos.Add("Nenhuma linha de cabeçalho encontrada (relatório vazio?).");

        // Conferência: soma da coluna de valor = total de cada grupo
        var colValor = tabela.Colunas.Select(Text.Key).FirstOrDefault(k => k.StartsWith("valor"));
        if (colValor is not null)
            foreach (var (g, i) in tabela.Grupos.Select((g, i) => (g, i)))
            {
                if (g.Total is null || g.Linhas.Count == 0 || (g.Rotulo ?? "").Contains("Geral", StringComparison.OrdinalIgnoreCase)) continue;
                var soma = g.Linhas.Sum(l => l.GetValueOrDefault(colValor) is decimal d ? d : 0);
                if (Math.Abs(soma - g.Total.Value) > 0.05m)
                    avisos.Add($"Grupo {i + 1}: soma ({soma:N2}) difere do Total ({g.Total:N2}).");
            }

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
                cab.Titulo,
                tabela.Colunas,
                TotalLinhas = tabela.TotalLinhas,
                TotalGeral = tabela.Grupos.LastOrDefault(g => (g.Rotulo ?? "").Contains("Geral", StringComparison.OrdinalIgnoreCase))?.Total ?? tabela.Grupos.Sum(g => g.Total ?? 0),
                tabela.Grupos,
            },
        };
    }
}

/// <summary>
/// Leitor provisório: guarda as linhas de texto do PDF (para a bateria gravar algo enquanto o leitor detalhado não existe).
/// </summary>
public sealed class PdfTextoParser(string id, string tituloEsperado) : IReportParser
{
    public string ReportId => id;
    public int Versao => 0;

    public ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null)
    {
        var pdf = PdfLayout.Read(filePath);
        var rows = PdfLayout.GroupRows(pdf.Words);
        var cab = CabecalhoThex.Ler(pdf, rows);
        if (rows.Count > 0 && !rows.Take(10).Any(r => r.Text.Contains(tituloEsperado, StringComparison.OrdinalIgnoreCase)))
            throw new ReportFormatException($"Não parece ser '{tituloEsperado}' (título não encontrado).");
        return new ParsedReport
        {
            Relatorio = id,
            Versao = Versao,
            DataReferencia = cab.Data ?? dataSolicitada ?? throw new ReportFormatException("Data do relatório não encontrada."),
            GeradoNoThexEm = cab.GeradoEm,
            Avisos = new() { "Leitor detalhado ainda não implementado: gravadas só as linhas de texto." },
            Dados = new { cab.Hotel, cab.Titulo, Paginas = pdf.Words.Select(w => w.Page).DefaultIfEmpty(0).Max(), Linhas = rows.Select(r => r.Text).ToList() },
        };
    }
}

/// <summary>Listas Interativas: JSON salvo pelo robô com as tabelas de impressão da página.</summary>
public sealed class ListaInterativaParser(string id) : IReportParser
{
    public string ReportId => id;
    public int Versao => 1;

    private sealed record Arquivo(string Url, List<string> Filtros, List<Tabela> Tabelas);
    private sealed record Tabela(string Titulo, List<string> Colunas, List<List<string>> Linhas, string Rodape);

    public ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null)
    {
        var arq = JsonSerializer.Deserialize<Arquivo>(File.ReadAllText(filePath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                  ?? throw new ReportFormatException("JSON da lista interativa vazio.");
        DateOnly? data = arq.Filtros.Select(f => DateOnly.TryParseExact(f, "dd/MM/yyyy", out var d) ? d : (DateOnly?)null).FirstOrDefault(d => d is not null);
        var avisos = new List<string>();
        if (arq.Tabelas.Count == 0) avisos.Add("Nenhuma tabela retornada (dia sem movimento?).");

        var tabelas = arq.Tabelas.Select(t =>
        {
            var chaves = t.Colunas.Select(Text.Key).ToList();
            var linhas = t.Linhas.Where(l => l.Count > 0 && l.Any(x => x.Length > 0)).Select(l =>
            {
                var d = new Dictionary<string, object?>();
                for (var i = 0; i < chaves.Count && i < l.Count; i++) d[chaves[i]] = PdfTabela.Valor(l[i]);
                return d;
            }).ToList();
            // "SANMA HOTEL Borderô | American Express Período de lançamento: ..." → "American Express"
            var grupo = Regex.Match(t.Titulo, @"\|\s*(.+?)\s*(Per[ií]odo|$)").Groups[1].Value.Trim();
            var primeira = t.Linhas.FirstOrDefault(l => l.Count > 0);
            if (primeira is not null && primeira.Count != t.Colunas.Count)
                avisos.Add($"Tabela '{grupo}': {primeira.Count} células para {t.Colunas.Count} colunas.");
            return new { Grupo = grupo, t.Titulo, t.Colunas, TotalLinhas = linhas.Count, Linhas = linhas };
        }).ToList();

        return new ParsedReport
        {
            Relatorio = id,
            Versao = Versao,
            DataReferencia = data ?? dataSolicitada ?? throw new ReportFormatException("Data da consulta não encontrada."),
            Avisos = avisos,
            Dados = new { TotalLinhas = tabelas.Sum(t => t.TotalLinhas), Tabelas = tabelas },
        };
    }
}
