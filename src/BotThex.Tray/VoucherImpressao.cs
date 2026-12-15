using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using BotThex.Core.Acessos;
using BotThex.Core.Config;

namespace BotThex.Tray;

/// <summary>
/// Desenha os vouchers para entregar: folha A4 com 6 cartões (2 × 3, com linhas de corte)
/// ou cupom de 80 mm (um por pessoa, para impressora térmica). Não imprime CPF nem outros dados pessoais além do nome.
/// </summary>
internal sealed class VoucherImpressao : PrintDocument
{
    private static readonly Color Marca = Color.FromArgb(166, 124, 58);   // dourado do "S" do favicon
    private static readonly Color Texto = Color.FromArgb(15, 23, 42);
    private static readonly Color Suave = Color.FromArgb(100, 116, 139);

    private readonly IReadOnlyList<Acesso> _acessos;
    private readonly AcessosConfig _cfg;
    private int _proximo;
    private static Bitmap? _logo;

    public VoucherImpressao(IReadOnlyList<Acesso> acessos, AcessosConfig cfg)
    {
        _acessos = acessos;
        _cfg = cfg;
        DocumentName = acessos.Count == 1 ? $"Voucher Wi-Fi - {acessos[0].Identificacao}" : $"Vouchers Wi-Fi ({acessos.Count})";
        AplicarFormato();
    }

    public bool Cupom => string.Equals(_cfg.FormatoImpressao, "Cupom", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ajusta papel e margens ao formato escolhido (chamar de novo se o formato mudar).</summary>
    public void AplicarFormato()
    {
        if (Cupom)
        {
            // 80 mm de largura; a altura é a de um voucher (as térmicas cortam por página)
            DefaultPageSettings.PaperSize = new PaperSize("Cupom 80 mm", 315, 390);
            DefaultPageSettings.Margins = new Margins(10, 10, 10, 10);
        }
        else
        {
            var a4 = PrinterSettings.IsValid
                ? PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(p => p.Kind == PaperKind.A4)
                : null;
            DefaultPageSettings.PaperSize = a4 ?? new PaperSize("A4", 827, 1169);
            DefaultPageSettings.Margins = new Margins(40, 40, 40, 40);
        }
        DefaultPageSettings.Landscape = false;
    }

    protected override void OnBeginPrint(PrintEventArgs e)
    {
        _proximo = 0;
        base.OnBeginPrint(e);
    }

    protected override void OnPrintPage(PrintPageEventArgs e)
    {
        var g = e.Graphics!;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        if (_acessos.Count == 0) { e.HasMorePages = false; return; }

        if (Cupom)
        {
            // Largura útil de uma térmica de 80 mm ≈ 72 mm (283 centésimos de polegada)
            var largura = Math.Min(e.MarginBounds.Width, 283);
            var area = new RectangleF(e.MarginBounds.Left + (e.MarginBounds.Width - largura) / 2f, e.MarginBounds.Top, largura, e.MarginBounds.Height);
            Cartao(g, area, _acessos[_proximo++], cupom: true);
        }
        else
        {
            const int colunas = 2, linhas = 3;
            var m = e.MarginBounds;
            float w = m.Width / (float)colunas, h = m.Height / (float)linhas;
            using var corte = new Pen(Color.FromArgb(203, 213, 225)) { DashStyle = DashStyle.Dash };
            for (var i = 0; i < colunas * linhas && _proximo < _acessos.Count; i++)
            {
                var r = new RectangleF(m.Left + (i % colunas) * w, m.Top + (i / colunas) * h, w, h);
                g.DrawRectangle(corte, r.X, r.Y, r.Width, r.Height);
                r.Inflate(-14, -12);
                Cartao(g, r, _acessos[_proximo++], cupom: false);
            }
        }
        e.HasMorePages = _proximo < _acessos.Count;
    }

    private void Cartao(Graphics g, RectangleF r, Acesso a, bool cupom)
    {
        var y = r.Top;
        var centro = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        var esquerda = new StringFormat { Trimming = StringTrimming.EllipsisCharacter };
        float Linha(string texto, Font fonte, Color cor, StringFormat? fmt = null, float espaco = 2)
        {
            using var b = new SolidBrush(cor);
            var tam = g.MeasureString(texto, fonte, (int)r.Width, fmt ?? centro);
            g.DrawString(texto, fonte, b, new RectangleF(r.Left, y, r.Width, tam.Height + 1), fmt ?? centro);
            y += tam.Height + espaco;
            return tam.Height;
        }

        // Cabeçalho: logo + hotel
        var logo = Logo();
        var tamLogo = cupom ? 34f : 28f;
        using (var fHotel = new Font("Segoe UI", cupom ? 12f : 11f, FontStyle.Bold))
        {
            var larguraNome = g.MeasureString(_cfg.NomeHotel, fHotel).Width;
            var x = r.Left + (r.Width - tamLogo - 6 - larguraNome) / 2f;
            g.DrawImage(logo, x, y, tamLogo, tamLogo);
            using var b = new SolidBrush(Texto);
            g.DrawString(_cfg.NomeHotel, fHotel, b, x + tamLogo + 6, y + (tamLogo - fHotel.GetHeight(g)) / 2f);
            y += tamLogo + 4;
        }
        using (var p = new Pen(Marca, 1.5f)) g.DrawLine(p, r.Left + r.Width * 0.15f, y, r.Right - r.Width * 0.15f, y);
        y += 6;

        using var fTitulo = new Font("Segoe UI", cupom ? 11f : 10f, FontStyle.Bold);
        using var fNome = new Font("Segoe UI", cupom ? 11f : 10.5f, FontStyle.Bold);
        using var fNormal = new Font("Segoe UI", cupom ? 8.5f : 8f);
        using var fPequena = new Font("Segoe UI", cupom ? 7.5f : 7f);
        using var fCodigo = new Font("Consolas", cupom ? 24f : 22f, FontStyle.Bold);

        Linha(_cfg.ImprimirEmIngles ? "Acesso ao Wi-Fi · Wi-Fi access" : "Acesso ao Wi-Fi", fTitulo, Marca);
        Linha(a.NomeCompleto, fNome, Texto, espaco: 0);
        var sub = a.Tipo == TipoAcesso.Hospede
            ? string.Join("  ·  ", new[] { a.Uh is { Length: > 0 } uh ? $"UH {uh}" : null, a.Reserva is { Length: > 0 } rs ? $"Reserva {rs}" : null }.Where(s => s is not null))
            : string.Join("  ·  ", new[] { a.Setor, a.Funcao }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (sub.Length > 0) Linha(sub, fNormal, Suave);
        y += cupom ? 6 : 3;

        // Código em destaque, numa caixa
        Linha(_cfg.ImprimirEmIngles ? "Código de acesso · Access code" : "Código de acesso", fPequena, Suave, espaco: 1);
        var hCod = fCodigo.GetHeight(g) + 8;
        var caixa = new RectangleF(r.Left + r.Width * 0.08f, y, r.Width * 0.84f, hCod);
        using (var fundo = new SolidBrush(Color.FromArgb(250, 246, 238))) g.FillRectangle(fundo, caixa);
        using (var borda = new Pen(Marca, 1.2f)) g.DrawRectangle(borda, caixa.X, caixa.Y, caixa.Width, caixa.Height);
        using (var b = new SolidBrush(Texto))
            g.DrawString(a.CodigoFormatado, fCodigo, b, caixa, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
        y += hCod + (cupom ? 8 : 5);

        // Rede e validade
        if (!string.IsNullOrWhiteSpace(_cfg.RedeWifi))
            Linha((_cfg.ImprimirEmIngles ? "Rede · Network: " : "Rede: ") + _cfg.RedeWifi.Trim(), fNome, Texto);
        var ate = a.Tipo == TipoAcesso.Hospede ? a.Partida ?? a.RemoverEm : a.RemoverEm;
        if (ate is { } d)
            Linha(a.Tipo == TipoAcesso.Hospede
                    ? (_cfg.ImprimirEmIngles ? $"Válido até o check-out · Valid until check-out: {d:dd/MM/yyyy}" : $"Válido até o check-out: {d:dd/MM/yyyy}")
                    : (_cfg.ImprimirEmIngles ? $"Válido até · Valid until: {d:dd/MM/yyyy}" : $"Válido até {d:dd/MM/yyyy}"),
                fNormal, Texto);
        y += cupom ? 6 : 3;

        // Instruções
        var rede = string.IsNullOrWhiteSpace(_cfg.RedeWifi) ? "à rede Wi-Fi do hotel" : $"à rede \"{_cfg.RedeWifi.Trim()}\"";
        var redeEn = string.IsNullOrWhiteSpace(_cfg.RedeWifi) ? "the hotel Wi-Fi" : $"\"{_cfg.RedeWifi.Trim()}\"";
        Linha($"1. Conecte-se {rede}.  2. Na página que abrir, digite o código.  " +
              "O código é pessoal e vale para todos os seus aparelhos.", fPequena, Suave, esquerda);
        if (_cfg.ImprimirEmIngles && y < r.Bottom - 20)
            Linha($"1. Connect to {redeEn}.  2. Enter the code on the page that opens. " +
                  "The code is personal and works on all your devices.", fPequena, Suave, esquerda);
    }

    private static Bitmap Logo() => _logo ??= Visual.Tamanho(128).ToBitmap();
}
