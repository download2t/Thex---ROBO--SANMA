using System.Drawing.Printing;
using BotThex.Core.Acessos;
using BotThex.Core.Config;

namespace BotThex.Tray;

/// <summary>Prévia e impressão dos vouchers selecionados (uma pessoa, várias ou a reserva/setor inteiro).</summary>
internal sealed class ImprimirVouchersForm : Form
{
    private readonly BotConfig _cfg;
    private readonly VoucherImpressao _doc;
    private readonly PrintPreviewControl _previa = new() { Dock = DockStyle.Fill, AutoZoom = true, BackColor = Color.FromArgb(226, 232, 240) };

    /// <param name="servico">Para registrar no histórico de cada acesso que o voucher foi impresso.</param>
    public ImprimirVouchersForm(BotConfig cfg, AcessosServico servico, IReadOnlyList<Acesso> acessos, string descricao, bool salvarPreferencias = true)
    {
        _cfg = cfg;
        _doc = new VoucherImpressao(acessos, cfg.Acessos);
        Text = $"Imprimir vouchers — {descricao}";
        Font = new Font("Segoe UI", 9.75f);
        Icon = Visual.Robo;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(980, 760);
        MinimumSize = new Size(700, 500);

        var formato = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
        formato.Items.AddRange(["Folha A4 — 6 por folha (recortar)", "Cupom 80 mm — um por pessoa"]);
        formato.SelectedIndex = _doc.Cupom ? 1 : 0;
        var rede = new TextBox { Width = 170, Text = cfg.Acessos.RedeWifi, PlaceholderText = "Nome da rede (SSID)" };
        var hotel = new TextBox { Width = 150, Text = cfg.Acessos.NomeHotel };
        var ingles = new CheckBox { Text = "Instruções também em inglês", AutoSize = true, Checked = cfg.Acessos.ImprimirEmIngles, Margin = new Padding(8, 6, 3, 3) };
        var impressoras = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        foreach (string p in PrinterSettings.InstalledPrinters) impressoras.Items.Add(p);
        var padrao = new PrinterSettings().PrinterName;
        impressoras.SelectedItem = impressoras.Items.Contains(padrao) ? padrao : impressoras.Items.Count > 0 ? impressoras.Items[0] : null;
        var imprimir = new Button { Text = $"Imprimir {acessos.Count} voucher(s)", AutoSize = true, Enabled = impressoras.Items.Count > 0 };
        var fechar = new Button { Text = "Fechar", AutoSize = true, DialogResult = DialogResult.Cancel };
        var resumo = new Label
        {
            AutoSize = true, ForeColor = Color.FromArgb(100, 116, 139), Margin = new Padding(3, 7, 3, 3),
            Text = impressoras.Items.Count == 0 ? "Nenhuma impressora instalada neste computador." : "",
        };

        static FlowLayoutPanel Par(string rotulo, Control campo)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 10, 0) };
            p.Controls.Add(new Label { Text = rotulo, AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            p.Controls.Add(campo);
            return p;
        }
        var opcoes = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(10, 8, 10, 4) };
        opcoes.Controls.AddRange([Par("Formato:", formato), Par("Rede Wi-Fi:", rede), Par("Hotel:", hotel), ingles]);
        var rodape = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(10, 6, 10, 8) };
        rodape.Controls.AddRange([Par("Impressora:", impressoras), imprimir, fechar, resumo]);

        Controls.Add(_previa);
        Controls.Add(opcoes);
        Controls.Add(rodape);
        _previa.Document = _doc;

        void Atualizar()
        {
            cfg.Acessos.FormatoImpressao = formato.SelectedIndex == 1 ? "Cupom" : "A4";
            cfg.Acessos.RedeWifi = rede.Text.Trim();
            cfg.Acessos.NomeHotel = string.IsNullOrWhiteSpace(hotel.Text) ? "Hotel" : hotel.Text.Trim();
            cfg.Acessos.ImprimirEmIngles = ingles.Checked;
            if (impressoras.SelectedItem is string imp) _doc.PrinterSettings.PrinterName = imp;
            _doc.AplicarFormato();
            _previa.Columns = _doc.Cupom ? Math.Min(3, acessos.Count) : 1;
            _previa.InvalidatePreview();
        }
        var atraso = new System.Windows.Forms.Timer { Interval = 400 };
        atraso.Tick += (_, _) => { atraso.Stop(); Atualizar(); };
        void Adiar() { atraso.Stop(); atraso.Start(); }
        formato.SelectedIndexChanged += (_, _) => Atualizar();
        ingles.CheckedChanged += (_, _) => Atualizar();
        impressoras.SelectedIndexChanged += (_, _) => Atualizar();
        rede.TextChanged += (_, _) => Adiar();
        hotel.TextChanged += (_, _) => Adiar();
        Atualizar();

        imprimir.Click += (_, _) =>
        {
            Atualizar();
            try
            {
                _doc.Print();
                foreach (var a in acessos) servico.Db.Evento("Voucher impresso", a.Id, $"{(_doc.Cupom ? "cupom 80 mm" : "folha A4")} · {_doc.PrinterSettings.PrinterName}");
                Impressos = acessos.Count;
                Close();
            }
            catch (Exception ex) { MessageBox.Show(this, "Não consegui imprimir: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        CancelButton = fechar;

        // As opções valem para as próximas impressões
        FormClosed += (_, _) => { if (!salvarPreferencias) return; try { cfg.SalvarPreferencias(); } catch { /* sem permissão de gravar: vale só nesta sessão */ } };
    }

    public int Impressos { get; private set; }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _doc.Dispose();
        base.Dispose(disposing);
    }
}
