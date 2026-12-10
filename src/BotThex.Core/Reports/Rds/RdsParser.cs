using BotThex.Core.Pdf;

namespace BotThex.Core.Reports.Rds;

/// <summary>
/// Lê o PDF "RDS - Resumo Diário de Situação" do THEx.
/// Estratégia: palavras com coordenadas -> seções pelo título -> colunas pelo cabeçalho (números alinhados à direita).
/// </summary>
public sealed class RdsParser : IReportParser
{
    public string ReportId => "rds";
    public int Versao => 1;

    private const string TServicos = "Serviços";
    private const string TAeB = "Alimentos e Bebidas";
    private const string TPagamentos = "Pagamentos";
    private const string TEstatisticas = "Estatísticas de Hospedagem";
    private const string TPrevisao = "Previsão de Ocupação";

    public ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null)
    {
        var pdf = PdfLayout.Read(filePath);
        var rows = PdfLayout.GroupRows(pdf.Words);
        if (rows.Count == 0) throw new ReportFormatException("PDF sem texto.");

        var tituloRow = rows.FirstOrDefault(r => r.Text.Contains("Resumo Diário de Situação", StringComparison.OrdinalIgnoreCase))
            ?? throw new ReportFormatException("Não parece ser um RDS (título 'Resumo Diário de Situação' não encontrado).");
        var dataRef = Text.FindDate(tituloRow.Text) ?? throw new ReportFormatException("Data do RDS não encontrada no título.");
        if (dataRef.Year < 2000)
            throw new ReportFormatException($"RDS vazio (data {dataRef:dd/MM/yyyy}): o filtro de data não foi aplicado no THEx.");
        var geradoEm = pdf.FooterRows.Select(f => Text.FindLongDateTime(f.Text)).FirstOrDefault(d => d is not null);

        var avisos = new List<string>();
        var dados = new RdsDados { Hotel = rows[0].Text };

        // Posição (Top) de cada título de seção
        double Titulo(string t) => rows.FirstOrDefault(r => r.Text.StartsWith(t, StringComparison.OrdinalIgnoreCase))?.Top
            ?? throw new ReportFormatException($"Seção '{t}' não encontrada no RDS.");
        var ordem = new[] { TServicos, TAeB, TPagamentos, TEstatisticas, TPrevisao }.Select(t => (t, top: Titulo(t))).ToList();
        IEnumerable<PdfWord> Regiao(string t)
        {
            var i = ordem.FindIndex(o => o.t == t);
            var ini = ordem[i].top;
            var fim = i + 1 < ordem.Count ? ordem[i + 1].top : double.MaxValue;
            return pdf.Words.Where(w => w.Bottom > ini + 2 && w.Bottom < fim - 2);
        }

        dados.Servicos = LerGrupo(Regiao(TServicos), TServicos, avisos);
        dados.AlimentosBebidas = LerGrupo(Regiao(TAeB), TAeB, avisos);
        dados.Pagamentos = LerGrupo(Regiao(TPagamentos), TPagamentos, avisos);
        dados.Estatisticas = LerEstatisticas(Regiao(TEstatisticas).ToList());
        dados.PrevisaoOcupacao = LerPrevisao(Regiao(TPrevisao).ToList(), avisos);

        if (dados.Estatisticas.Count < 20) avisos.Add($"Estatísticas com poucos indicadores ({dados.Estatisticas.Count}).");
        if (dados.Estatisticas.Any(e => e.Diario is null || e.Mensal is null || e.Anual is null))
            avisos.Add("Algum indicador das estatísticas veio sem valor.");

        return new ParsedReport
        {
            Relatorio = ReportId,
            Versao = Versao,
            DataReferencia = dataRef,
            GeradoNoThexEm = geradoEm,
            Avisos = avisos,
            Dados = dados,
        };
    }

    /// <summary>Tabelas Serviços / A&B / Pagamentos: 1ª linha = cabeçalho, demais = itens, "Subtotal" no fim.</summary>
    private static RdsGrupo LerGrupo(IEnumerable<PdfWord> words, string secao, List<string> avisos)
    {
        var rows = PdfLayout.GroupRows(words);
        var header = rows.FirstOrDefault(r => r.Text.Contains("Total Bruto"))
            ?? throw new ReportFormatException($"Cabeçalho da seção '{secao}' não encontrado.");
        var cols = PdfLayout.HeaderColumns(header.Words);

        var grupo = new RdsGrupo();
        foreach (var row in rows.Where(r => r.Top > header.Top))
        {
            var valores = PdfLayout.ValuesByRightEdge(row.Numbers, cols);
            if (valores.Count == 0) continue;
            var linha = new RdsLinha
            {
                Nome = row.Label,
                Chave = Text.Slug(row.Label.Replace("+", " entrada").Replace("-", " saida")),
                TotalBruto = Pega(valores, "totalBruto"),
                Desconto = Pega(valores, "desconto", "descontos"),
                Estornos = Pega(valores, "estornos"),
                Ajuste = Pega(valores, "ajuste"),
                TotalLiquido = Pega(valores, "totalLiquido"),
                Percentual = Pega(valores, "percentual"),
                Mensal = Pega(valores, "mensal"),
                Anual = Pega(valores, "anual"),
            };
            if (linha.Nome.Equals("Subtotal", StringComparison.OrdinalIgnoreCase)) grupo.Subtotal = linha;
            else grupo.Linhas.Add(linha);
        }

        if (grupo.Linhas.Count == 0) throw new ReportFormatException($"Seção '{secao}' sem linhas.");
        if (grupo.Subtotal is null) avisos.Add($"Seção '{secao}' sem Subtotal.");
        else
        {
            // Conferência: soma das linhas = subtotal (detecta coluna lida errada)
            var soma = grupo.Linhas.Sum(l => l.TotalLiquido ?? 0);
            if (Math.Abs(soma - (grupo.Subtotal.TotalLiquido ?? 0)) > 0.05m)
                avisos.Add($"Seção '{secao}': soma das linhas ({soma:N2}) difere do Subtotal ({grupo.Subtotal.TotalLiquido:N2}).");
        }
        return grupo;
    }

    private static decimal? Pega(Dictionary<string, decimal> v, params string[] keys)
    {
        foreach (var k in keys) if (v.TryGetValue(k, out var x)) return x;
        return null;
    }

    /// <summary>Dois painéis lado a lado, cada um com Diário / Mensal / Anual.</summary>
    private static List<RdsIndicador> LerEstatisticas(List<PdfWord> words)
    {
        var headerRow = PdfLayout.GroupRows(words).FirstOrDefault(r => r.Words.Count(w => w.Text == "Diário") >= 2)
            ?? throw new ReportFormatException("Cabeçalho das Estatísticas de Hospedagem não encontrado.");
        var h = headerRow.Words;
        var anualEsq = h.First(w => w.Text == "Anual");
        var divisao = anualEsq.Right + 15; // painel direito começa logo após a coluna "Anual" da esquerda

        var lista = new List<RdsIndicador>();
        foreach (var lado in new[] { true, false })
        {
            bool NoLado(PdfWord w) => lado ? w.Left < divisao : w.Left >= divisao;
            var cols = PdfLayout.HeaderColumns(h.Where(NoLado));
            var corpo = words.Where(w => w.Bottom > headerRow.Top + 2 && NoLado(w));
            foreach (var row in PdfLayout.GroupRows(corpo, tolerance: 4))
            {
                if (string.IsNullOrEmpty(row.Label)) continue;
                var v = PdfLayout.ValuesByRightEdge(row.Numbers, cols);
                lista.Add(new RdsIndicador
                {
                    Nome = row.Label,
                    Chave = Text.Slug(row.Label),
                    Diario = Pega(v, "diario"),
                    Mensal = Pega(v, "mensal"),
                    Anual = Pega(v, "anual"),
                });
            }
        }
        return lista;
    }

    /// <summary>Linhas "Data", "Ocupação" e "%" (às vezes na página 2), casadas pela posição horizontal.</summary>
    private static List<RdsPrevisao> LerPrevisao(List<PdfWord> words, List<string> avisos)
    {
        var rows = PdfLayout.GroupRows(words);
        var datas = rows.FirstOrDefault(r => r.Words.FirstOrDefault()?.Text == "Data");
        if (datas is null) { avisos.Add("Previsão de Ocupação sem linha de datas."); return new(); }
        var ocup = rows.FirstOrDefault(r => r.Words.FirstOrDefault()?.Text == "Ocupação");
        var perc = rows.FirstOrDefault(r => r.Words.FirstOrDefault()?.Text == "%");

        PdfWord? NaColuna(PdfRow? r, PdfWord d) => r?.Numbers.Where(n => Math.Abs(n.Center - d.Center) < 25).MinBy(n => Math.Abs(n.Center - d.Center));

        var lista = new List<RdsPrevisao>();
        foreach (var d in datas.Words.Skip(1))
        {
            if (Text.FindDate(d.Text) is not { } data) continue;
            var o = NaColuna(ocup, d);
            var p = NaColuna(perc, d);
            lista.Add(new RdsPrevisao
            {
                Data = data,
                Ocupacao = o is null ? null : (int)BrNumber.Parse(o.Text),
                Percentual = p is null ? null : BrNumber.Parse(p.Text),
            });
        }
        if (perc is null) avisos.Add("Previsão de Ocupação sem linha de %.");
        return lista;
    }
}
