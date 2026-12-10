using System.Text.RegularExpressions;

namespace BotThex.Core.Pdf;

/// <summary>
/// Leitor genérico de relatórios em colunas do THEx (Borderô, Estornos e Descontos, Exercício Diário...).
///  - Colunas: pela linha de cabeçalho (que se repete a cada página/grupo).
///  - Linhas: cada valor da "coluna âncora" (sempre em 1 linha, ex.: Hora) marca uma linha; textos quebrados
///    em 2-3 linhas (nomes longos) são juntados à âncora mais próxima na vertical.
///  - Grupos: terminam numa linha "Total &lt;valor&gt;".
/// </summary>
public sealed class PdfTabelaConfig
{
    /// <summary>Palavras que precisam estar na linha de cabeçalho (ex.: "Descrição", "Valor").</summary>
    public required string[] Cabecalho { get; init; }
    /// <summary>Chave da coluna âncora (Text.Key do nome no cabeçalho, ex.: "hora").</summary>
    public required string ColunaAncora { get; init; }
    public required Regex AncoraRegex { get; init; }
    /// <summary>Distância vertical máxima (pt) entre uma palavra e a âncora da sua linha.</summary>
    public double ToleranciaLinha { get; init; } = 12;
    /// <summary>Palavra que inicia a linha de total do grupo.</summary>
    public string[] PalavrasTotal { get; init; } = { "Total" };
    /// <summary>Linhas que encerram a tabela (ex.: início de outro quadro no fim do relatório).</summary>
    public string[] Parada { get; init; } = Array.Empty<string>();
}

public sealed class PdfTabelaResultado
{
    public List<string> Colunas { get; } = new();
    public List<PdfTabelaGrupo> Grupos { get; } = new();
    public int TotalLinhas => Grupos.Sum(g => g.Linhas.Count);
}

public sealed class PdfTabelaGrupo
{
    public List<Dictionary<string, object?>> Linhas { get; } = new();
    public string? Rotulo { get; set; }
    public decimal? Total { get; set; }
}

public static class PdfTabela
{
    public static PdfTabelaResultado Ler(PdfContent pdf, PdfTabelaConfig cfg)
    {
        var rows = PdfLayout.GroupRows(pdf.Words, 2.5);
        bool EhCabecalho(PdfRow r) => cfg.Cabecalho.All(h => r.Words.Any(w => w.Text.Equals(h, StringComparison.OrdinalIgnoreCase)));
        var headers = rows.Where(EhCabecalho).ToList();
        var res = new PdfTabelaResultado();
        if (headers.Count == 0) return res;

        var cols = PdfLayout.HeaderColumns(headers[0].Words, joinGap: 4);
        res.Colunas.AddRange(cols.Select(c => c.Name));
        var ancoraCol = cols.FindIndex(c => c.Key == cfg.ColunaAncora);
        if (ancoraCol < 0) throw new InvalidOperationException($"Coluna âncora '{cfg.ColunaAncora}' não está no cabeçalho.");

        // Limites entre colunas = ponto médio entre os centros
        var centros = cols.Select(c => c.Center).ToArray();
        int ColunaDe(PdfWord w)
        {
            var x = w.Center;
            for (var i = 0; i < centros.Length - 1; i++)
                if (x < (centros[i] + centros[i + 1]) / 2) return i;
            return centros.Length - 1;
        }

        // Regiões: de cada cabeçalho até o próximo
        var paradas = rows.Where(r => cfg.Parada.Any(p => r.Text.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && !EhCabecalho(r)).Select(r => r.Top).ToList();
        var regioes = headers.Select((h, i) =>
        {
            var fim = i + 1 < headers.Count ? headers[i + 1].Top - 8 : double.MaxValue;
            var p = paradas.Where(t => t > h.Top).DefaultIfEmpty(double.MaxValue).Min();
            return (Ini: h.Top + 3, Fim: Math.Min(fim, p - 2));
        }).ToList();
        var headerTops = headers.Select(h => h.Top).ToHashSet();

        // Totais: "Total <número>"
        var totais = rows.Where(r => r.Words.Count >= 1
                                     && cfg.PalavrasTotal.Any(p => r.Words[0].Text.Equals(p, StringComparison.OrdinalIgnoreCase))
                                     && (r.Words.Skip(1).Any(w => w.IsNumber) || r.Words.Count == 1))
                         .Select(r => (Top: r.Top, Rotulo: string.Join(" ", r.Words.TakeWhile(w => !w.IsNumber).Select(w => w.Text)), Valor: r.Words.Skip(1).FirstOrDefault(w => w.IsNumber) is { } n ? BrNumber.Parse(n.Text) : (decimal?)null))
                         .ToList();
        var totalTops = totais.Select(t => t.Top).ToList();
        // "Total" sozinho numa linha com os valores logo abaixo (quebra do PDF)
        for (var i = 0; i < totais.Count; i++)
        {
            if (totais[i].Valor is not null) continue;
            var abaixo = rows.FirstOrDefault(r => r.Top > totais[i].Top && r.Top - totais[i].Top < 8 && r.Words.Count > 0 && r.Words[0].IsNumber);
            if (abaixo is null) continue;
            totais[i] = (totais[i].Top, totais[i].Rotulo, BrNumber.Parse(abaixo.Words[0].Text));
            totalTops.Add(abaixo.Top);
        }

        var dados = pdf.Words.Where(w => regioes.Any(g => w.Bottom > g.Ini && w.Bottom < g.Fim)
                                         && !totalTops.Any(t => Math.Abs(t - w.Bottom) < 2))
                             .ToList();

        // Âncoras
        var ancoras = dados.Where(w => ColunaDe(w) == ancoraCol && cfg.AncoraRegex.IsMatch(w.Text))
                           .OrderBy(w => w.Bottom).ToList();
        var celulas = ancoras.Select(_ => new List<PdfWord>[cols.Count]).ToList();
        foreach (var w in dados)
        {
            var reg = regioes.FindIndex(g => w.Bottom > g.Ini && w.Bottom < g.Fim);
            var melhor = -1; var dist = double.MaxValue;
            for (var i = 0; i < ancoras.Count; i++)
            {
                var a = ancoras[i];
                if (regioes.FindIndex(g => a.Bottom > g.Ini && a.Bottom < g.Fim) != reg) continue;
                var d = Math.Abs(a.Bottom - w.Bottom);
                if (d < dist) { dist = d; melhor = i; }
            }
            if (melhor < 0 || dist > cfg.ToleranciaLinha) continue;
            var col = ColunaDe(w);
            (celulas[melhor][col] ??= new()).Add(w);
        }

        // Monta linhas e separa grupos pelos totais
        var grupo = new PdfTabelaGrupo();
        var iTotal = 0;
        for (var i = 0; i < ancoras.Count; i++)
        {
            while (iTotal < totais.Count && totais[iTotal].Top < ancoras[i].Bottom)
            {
                grupo.Rotulo = totais[iTotal].Rotulo; grupo.Total = totais[iTotal++].Valor;
                res.Grupos.Add(grupo);
                grupo = new PdfTabelaGrupo();
            }
            var linha = new Dictionary<string, object?>();
            for (var c = 0; c < cols.Count; c++)
            {
                var ws = celulas[i][c];
                var texto = ws is null ? "" : string.Join(" ", ws.OrderBy(x => Math.Round(x.Bottom)).ThenBy(x => x.Left).Select(x => x.Text));
                linha[cols[c].Key] = Valor(texto);
            }
            grupo.Linhas.Add(linha);
        }
        while (iTotal < totais.Count && (grupo.Linhas.Count > 0 || iTotal == totais.Count - 1))
        {
            grupo.Rotulo = totais[iTotal].Rotulo; grupo.Total = totais[iTotal++].Valor;
            res.Grupos.Add(grupo);
            grupo = new PdfTabelaGrupo();
        }
        if (grupo.Linhas.Count > 0) res.Grupos.Add(grupo);
        return res;
    }

    /// <summary>Número brasileiro vira decimal; texto vazio vira null; resto fica texto.</summary>
    public static object? Valor(string texto)
    {
        texto = texto.Trim();
        if (texto.Length == 0) return null;
        var semMoeda = texto.Replace("R$", "").Replace(" ", "");
        // Só converte números "de valor" (com vírgula decimal); códigos como 0720 continuam texto
        if (semMoeda.Contains(',') && BrNumber.TryParse(semMoeda, out var v)) return v;
        return texto;
    }
}
