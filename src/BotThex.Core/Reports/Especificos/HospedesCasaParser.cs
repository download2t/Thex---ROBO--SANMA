using System.Text.RegularExpressions;
using BotThex.Core.Pdf;
using BotThex.Core.Reports.Genericos;

namespace BotThex.Core.Reports.Especificos;

/// <summary>
/// "Hóspedes na Casa" (InHouseGuestsReport): blocos por reserva.
///   Linha da reserva:  CÓDIGO-00001  Cód. UH 0402  Tipo UH JUNIOR SUITE  Cliente ...  AD/C1/C2/C3 2 / 0 / 0 / 0  Valor  Pensão
///   Cabeçalho:         Sobrenome | Nome | Tipo de hóspede | Data de Nascimento | Idade | Bloqueio de PDV | Data Chegada | Data Partida | E-mail | Telefone
///   Uma linha por hóspede (o e-mail às vezes quebra na linha de baixo).
/// Minimização (LGPD): só sai o que os acessos precisam — sem data de nascimento, e-mail e telefone.
/// </summary>
public sealed class HospedesCasaParser : IReportParser
{
    public string ReportId => "hospedes-casa";
    public int Versao => 1;

    private static readonly Regex CodigoReserva = new(@"^[A-Z0-9]{6,}-\d{5}$");
    private static readonly Regex Data = new(@"^\d{2}/\d{2}/\d{4}$");

    public sealed record Hospede(string Sobrenome, string Nome, string Tipo, int? Idade, DateOnly Chegada, DateOnly Partida);
    public sealed record Reserva(string Codigo, string Uh, string TipoUh, string Cliente, int Adultos, int Criancas, List<Hospede> Hospedes);

    public ParsedReport Parse(string filePath, DateOnly? dataSolicitada = null)
    {
        var pdf = PdfLayout.Read(filePath);
        var rows = PdfLayout.GroupRows(pdf.Words);
        var cab = CabecalhoThex.Ler(pdf, rows);
        if (!rows.Take(8).Any(r => r.Text.Contains("Hóspedes na Casa", StringComparison.OrdinalIgnoreCase)))
            throw new ReportFormatException("Não parece ser o relatório Hóspedes na Casa.");

        var avisos = new List<string>();
        var reservas = new List<Reserva>();
        Reserva? atual = null;

        // Colunas pelo cabeçalho "Sobrenome Nome Idade Data Chegada Data Partida E-mail Telefone"
        var cabecalho = rows.FirstOrDefault(r => r.Words.Count > 0 && r.Words[0].Text == "Sobrenome")
            ?? throw new ReportFormatException("Cabeçalho dos hóspedes (Sobrenome / Nome) não encontrado.");
        double X(string palavra, int ordem = 0) =>
            cabecalho.Words.Where(w => w.Text == palavra).Select(w => w.Left).ElementAtOrDefault(ordem);
        var xNome = X("Nome") - 8;
        var xChegada = X("Chegada");
        var xPartida = X("Partida");
        if (xNome <= 0 || xChegada <= 0 || xPartida <= 0)
            throw new ReportFormatException("Colunas Nome/Chegada/Partida não encontradas no cabeçalho.");

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Words.Count == 0) continue;

            var cod = r.Words.FirstOrDefault(w => CodigoReserva.IsMatch(w.Text));
            if (cod is not null && r.Words.Any(w => w.Text == "UH"))
            {
                atual = LerReserva(r, cod.Text);
                if (atual.TipoUh == "")
                {
                    // Tipo de UH longo quebra em volta da linha: "SUPERIOR" (linha "Cód.") / "QUEEN" (linha "Reserva")
                    var xTipo = r.Words.Where(w => w.Text == "UH").Select(w => w.Right).Skip(1).FirstOrDefault();
                    var xCliente = r.Words.FirstOrDefault(w => w.Text == "Cliente")?.Left ?? xTipo + 50;
                    IEnumerable<string> Partes(int j) => j >= 0 && j < rows.Count && Math.Abs(rows[j].Top - r.Top) < 8
                        ? rows[j].Words.Where(w => w.Left > xTipo && w.Right < xCliente).Select(w => w.Text) : [];
                    atual = atual with { TipoUh = string.Join(" ", Partes(i - 1).Concat(Partes(i + 1))) };
                }
                reservas.Add(atual);
                continue;
            }

            var datas = r.Words.Where(w => Data.IsMatch(w.Text)).ToList();
            var chegada = datas.Where(d => Math.Abs(d.Left - xChegada) < 25).Select(d => DateOnly.ParseExact(d.Text, "dd/MM/yyyy")).FirstOrDefault();
            var partida = datas.Where(d => Math.Abs(d.Left - xPartida) < 25).Select(d => DateOnly.ParseExact(d.Text, "dd/MM/yyyy")).FirstOrDefault();
            if (chegada == default || partida == default)
            {
                // Linha que não é cabeçalho nem quebra de e-mail, mas tem texto na área do nome: avisa (layout mudou?)
                if (atual is not null && datas.Count == 0 && r.Words.Any(w => w.Left < xNome + 60)
                    && !EhCabecalho(r) && !r.Words.Any(w => w.Text.Contains('@')))
                    avisos.Add($"Linha não reconhecida na reserva {atual.Codigo} (nome quebrado em duas linhas?).");
                continue;
            }
            if (atual is null) { avisos.Add("Hóspede antes da primeira reserva — ignorado."); continue; }

            // Tipo de hóspede começa na palavra "Hóspede" (ex.: "Hóspede Lazer"); nome vai de xNome até lá
            var antesDasDatas = r.Words.Where(w => w.Left < datas[0].Left).ToList();
            var iTipo = antesDasDatas.FindLastIndex(w => w.Text.StartsWith("Hóspede", StringComparison.OrdinalIgnoreCase) && w.Left > xNome);
            var nomeAte = iTipo >= 0 ? antesDasDatas[iTipo].Left : datas[0].Left;
            var sobrenome = Juntar(antesDasDatas.Where(w => w.Left < xNome));
            var nome = Juntar(antesDasDatas.Where(w => w.Left >= xNome && w.Left < nomeAte));
            var tipo = iTipo >= 0 ? Juntar(antesDasDatas.Skip(iTipo)) : "";
            // Idade: número inteiro logo depois da data de nascimento (antes da chegada)
            var idadeTxt = r.Words.FirstOrDefault(w => w.Left > (datas.Count > 2 ? datas[0].Right : 0) && w.Left < xChegada - 30 && Regex.IsMatch(w.Text, @"^\d{1,3}$"))?.Text;

            if (string.IsNullOrWhiteSpace(nome) && string.IsNullOrWhiteSpace(sobrenome))
            {
                avisos.Add($"Hóspede sem nome na reserva {atual.Codigo} — ignorado.");
                continue;
            }
            atual.Hospedes.Add(new Hospede(sobrenome, nome, tipo, idadeTxt is null ? null : int.Parse(idadeTxt), chegada, partida));
        }

        if (reservas.Count == 0) throw new ReportFormatException("Nenhuma reserva encontrada.");
        foreach (var semHospede in reservas.Where(x => x.Hospedes.Count == 0))
            avisos.Add($"Reserva {semHospede.Codigo} sem hóspedes listados.");

        var gerado = cab.GeradoEm;
        return new ParsedReport
        {
            Relatorio = ReportId,
            Versao = Versao,
            DataReferencia = gerado is null ? DateOnly.FromDateTime(DateTime.Today) : DateOnly.FromDateTime(gerado.Value),
            GeradoNoThexEm = gerado,
            Avisos = avisos,
            Dados = new
            {
                TotalReservas = reservas.Count,
                TotalHospedes = reservas.Sum(x => x.Hospedes.Count),
                Reservas = reservas,
            },
        };
    }

    /// <summary>Lista tipada (para a sincronização de acessos, sem passar pelo JSON).</summary>
    public static IReadOnlyList<Reserva> Reservas(ParsedReport r)
    {
        var p = r.Dados.GetType().GetProperty("Reservas")?.GetValue(r.Dados);
        return p as List<Reserva> ?? throw new InvalidOperationException("Dados não são do relatório Hóspedes na Casa.");
    }

    private static Reserva LerReserva(PdfRow r, string codigo)
    {
        var w = r.Words.Select(x => x.Text).ToList();
        // "Cód. UH 0402 Tipo UH JUNIOR SUITE Cliente NOME AD/C1/C2/C3 2 / 0 / 0 / 0 0,00 Café da Manhã"
        var iUh = w.IndexOf("UH");
        var uh = iUh >= 0 && iUh + 1 < w.Count ? w[iUh + 1] : "";
        var iTipoUh = w.FindIndex(iUh + 1, x => x == "UH");
        var iCliente = w.IndexOf("Cliente");
        var iPax = w.FindIndex(x => x.StartsWith("AD/"));
        var tipoUh = iTipoUh >= 0 && iCliente > iTipoUh ? string.Join(" ", w.Skip(iTipoUh + 1).Take(iCliente - iTipoUh - 1)) : "";
        var cliente = iCliente >= 0 && iPax > iCliente ? string.Join(" ", w.Skip(iCliente + 1).Take(iPax - iCliente - 1)) : "";
        var pax = iPax >= 0 ? w.Skip(iPax + 1).Where(x => x != "/").Take(4).Select(x => int.TryParse(x, out var n) ? n : 0).ToList() : new List<int>();
        return new Reserva(codigo, uh, tipoUh, cliente, pax.ElementAtOrDefault(0), pax.Skip(1).Sum(), new List<Hospede>());
    }

    private static bool EhCabecalho(PdfRow r) =>
        r.Words[0].Text is "Sobrenome" or "Reserva" or "Cód." || r.Text.Contains("Nascimento") || r.Text.StartsWith("Tipo de");

    private static string Juntar(IEnumerable<PdfWord> ws) => string.Join(" ", ws.Select(x => x.Text)).Trim();
}
