using BotThex.Core.Acessos;
using BotThex.Core.Config;

namespace BotThex.Tray;

/// <summary>
/// Acessos > Sincronização: dois caminhos para atualizar os vouchers dos hóspedes.
/// Automática: o robô baixa o Hóspedes na Casa do THEx (agora ou a cada N minutos).
/// Manual: alguém exporta o PDF no THEx e escolhe aqui — para quando o download automático estiver com problema.
/// </summary>
internal sealed class SincronizacaoPanel : UserControl
{
    private static readonly Color Verde = Color.FromArgb(21, 128, 61);
    private static readonly Color Vermelho = Color.FromArgb(185, 28, 28);
    private static readonly Color Laranja = Color.FromArgb(194, 65, 12);
    private static readonly Color Cinza = Color.FromArgb(100, 116, 139);
    private static readonly Color Azul = Color.FromArgb(37, 99, 235);
    private static readonly Color Borda = Color.FromArgb(226, 232, 240);

    private readonly BotConfig _cfg;
    private AcessosServico? _servico;
    private readonly Label _status = new() { AutoSize = true, ForeColor = Cinza, MaximumSize = new Size(900, 0), Margin = new Padding(0, 2, 0, 10) };

    // Automática
    private readonly CheckBox _auto = new() { Text = "Sincronizar automaticamente a cada", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
    private readonly NumericUpDown _intervalo = new() { Minimum = 10, Maximum = 1440, Increment = 10, Width = 70 };
    private readonly Button _salvarAuto = new() { Text = "Salvar", AutoSize = true, Enabled = false };
    private readonly Button _btThex = Primario("⟳  Baixar do THEx e sincronizar agora");

    // Manual (PDF)
    private readonly Panel _soltar = new() { Height = 74, Dock = DockStyle.Top, Cursor = Cursors.Hand, AllowDrop = true, Margin = new Padding(0, 6, 0, 6) };
    private readonly Label _soltarTexto = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Cinza,
        Text = "Arraste o PDF aqui\nou clique para escolher o arquivo",
    };
    private readonly Label _previa = new() { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 6, 0, 6) };
    private readonly Button _btAplicar = Primario("✔  Aplicar sincronização");
    private readonly Button _btLimpar = new() { Text = "Trocar arquivo", AutoSize = true, Visible = false, Padding = new Padding(8, 2, 8, 2) };
    private AcessosServico.PreviaPdf? _previaAtual;

    private readonly TextBox _log = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
        Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(248, 250, 252), BorderStyle = BorderStyle.FixedSingle,
    };

    /// <summary>"Baixar do THEx e sincronizar agora".</summary>
    public event EventHandler? SincronizarThexClicado;
    /// <summary>Ligou/desligou o automático ou mudou o intervalo (a bandeja recalcula a próxima).</summary>
    public event EventHandler? AutomaticoAlterado;
    /// <summary>Quem aplica o PDF é a bandeja (não deixa rodar junto com a sincronização automática). Devolve o resumo.</summary>
    public Func<AcessosServico.PreviaPdf, Task<ResultadoSync>>? AplicarPdf { get; set; }

    public SincronizacaoPanel(BotConfig cfg)
    {
        _cfg = cfg;
        Dock = DockStyle.Fill;
        BackColor = Color.White;

        var titulo = new Label { Text = "Sincronização dos acessos", AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 2) };
        var topo = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        topo.Controls.AddRange([titulo, _status]);

        // ----- Cartão: automática -----
        _intervalo.Value = Math.Clamp(cfg.Acessos.IntervaloMinutos, 10, 1440);
        _auto.Checked = cfg.Acessos.Ativo;
        var linhaAuto = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 0) };
        linhaAuto.Controls.AddRange([_auto, _intervalo, new Label { Text = "minutos", AutoSize = true, Margin = new Padding(4, 6, 10, 0) }, _salvarAuto]);
        void Mudou(object? s, EventArgs e) => _salvarAuto.Enabled = _auto.Checked != _cfg.Acessos.Ativo || (int)_intervalo.Value != _cfg.Acessos.IntervaloMinutos;
        _auto.CheckedChanged += Mudou;
        _intervalo.ValueChanged += Mudou;
        _salvarAuto.Click += (_, _) => SalvarAutomatico();
        _btThex.Click += (s, e) => SincronizarThexClicado?.Invoke(this, e);
        var cartaoAuto = Cartao("Automática — baixar do THEx", Azul,
            "O robô entra no THEx, baixa o relatório Hóspedes na Casa e atualiza os vouchers: cria para quem chegou, " +
            "ajusta UH e prorrogação e apaga no dia seguinte à partida.",
            linhaAuto, _btThex);

        // ----- Cartão: manual (PDF) -----
        _soltar.Controls.Add(_soltarTexto);
        _soltar.Paint += (_, e) =>
        {
            using var p = new Pen(Color.FromArgb(148, 163, 184), 1.5f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            e.Graphics.DrawRectangle(p, 1, 1, _soltar.Width - 3, _soltar.Height - 3);
        };
        _soltar.BackColor = Color.FromArgb(248, 250, 252);
        foreach (Control c in new Control[] { _soltar, _soltarTexto }) c.Click += (_, _) => EscolherPdf();
        _soltar.DragEnter += (_, e) =>
            e.Effect = e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f && f[0].EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                ? DragDropEffects.Copy : DragDropEffects.None;
        _soltar.DragDrop += async (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f) await CarregarPdfAsync(f[0]); };
        _btAplicar.Enabled = false;
        _btAplicar.Click += async (_, _) => await AplicarAsync();
        _btLimpar.Click += (_, _) => EscolherPdf();
        var botoesPdf = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        botoesPdf.Controls.AddRange([_btAplicar, _btLimpar]);
        var cartaoPdf = Cartao("Manual — enviar o PDF", Laranja,
            "Use quando o download automático falhar. No THEx, abra Relatórios > Hóspedes na Casa, exporte em PDF e escolha o arquivo aqui. " +
            "Você vê a prévia antes de aplicar. Só vale o relatório gerado hoje.",
            _soltar, _previa, botoesPdf);

        var cartoes = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        cartoes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cartoes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cartoes.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        cartoes.Controls.Add(cartaoAuto, 0, 0);
        cartoes.Controls.Add(cartaoPdf, 1, 0);

        var registro = new GroupBox { Text = "Registro da sincronização", Dock = DockStyle.Fill, Padding = new Padding(6), Margin = new Padding(0, 10, 0, 0) };
        registro.Controls.Add(_log);
        var espaco = new Panel { Dock = DockStyle.Top, Height = 10 };

        var raiz = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12) };
        raiz.Controls.Add(registro);
        raiz.Controls.Add(espaco);
        raiz.Controls.Add(cartoes);
        raiz.Controls.Add(topo);
        Controls.Add(raiz);
        LimparPrevia();
    }

    private AcessosServico Servico => _servico ??= new AcessosServico(_cfg, AdicionarLog);

    private static Button Primario(string texto)
    {
        var b = new Button
        {
            Text = texto, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(37, 99, 235), ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.75f, FontStyle.Bold), Padding = new Padding(10, 4, 10, 4), Margin = new Padding(0, 8, 8, 0), Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderSize = 0;
        b.EnabledChanged += (_, _) => b.BackColor = b.Enabled ? Color.FromArgb(37, 99, 235) : Color.FromArgb(203, 213, 225);
        return b;
    }

    /// <summary>Cartão com faixa colorida, título, explicação e o conteúdo.</summary>
    private static Panel Cartao(string titulo, Color cor, string explicacao, params Control[] conteudo)
    {
        var corpo = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(14, 10, 12, 12) };
        corpo.Controls.Add(new Label { Text = titulo, AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), ForeColor = cor, Margin = new Padding(0, 0, 0, 4) });
        corpo.Controls.Add(new Label { Text = explicacao, AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = Color.FromArgb(71, 85, 105), Margin = new Padding(0, 0, 0, 4) });
        foreach (var c in conteudo) corpo.Controls.Add(c);
        var cartao = new Panel { Dock = DockStyle.Fill, AutoSize = true, BackColor = Color.White, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(4, 0, 0, 0) };
        cartao.Controls.Add(corpo);
        cartao.Paint += (_, e) =>
        {
            using var p = new Pen(Borda);
            e.Graphics.DrawRectangle(p, 0, 0, cartao.Width - 1, cartao.Height - 1);
            using var b = new SolidBrush(cor);
            e.Graphics.FillRectangle(b, 0, 0, 4, cartao.Height);
        };
        // A área de soltar o PDF acompanha a largura do cartão
        corpo.Resize += (_, _) =>
        {
            var w = Math.Max(200, corpo.ClientSize.Width - corpo.Padding.Horizontal);
            foreach (Control c in corpo.Controls)
            {
                if (c is Panel { Dock: DockStyle.Top } p) p.Width = w;
                // Textos quebram na largura real do cartão (senão a altura calculada fica curta e corta os botões)
                if (c is Label { AutoSize: true } l && l.MaximumSize.Width != w) l.MaximumSize = new Size(w, 0);
            }
        };
        return cartao;
    }

    // ---------------- Estado vindo da bandeja ----------------

    public void DefinirStatus(string texto, bool ocupado)
    {
        if (InvokeRequired) { BeginInvoke(() => DefinirStatus(texto, ocupado)); return; }
        _status.Text = texto;
        _btThex.Enabled = !ocupado;
        _btThex.Text = ocupado ? "⟳  Sincronizando..." : "⟳  Baixar do THEx e sincronizar agora";
        _btAplicar.Enabled = !ocupado && _previaAtual is { PodeAplicar: true };
    }

    public void AdicionarLog(string linha)
    {
        if (InvokeRequired) { BeginInvoke(() => AdicionarLog(linha)); return; }
        if (_log.TextLength > 200_000) _log.Clear();
        _log.AppendText((linha.Length > 9 && linha[2] == ':' ? linha : $"{DateTime.Now:HH:mm:ss} {linha}") + Environment.NewLine);
    }

    /// <summary>Recarrega os valores do automático (podem ter mudado em Configurar UniFi).</summary>
    public void Recarregar()
    {
        _auto.Checked = _cfg.Acessos.Ativo;
        _intervalo.Value = Math.Clamp(_cfg.Acessos.IntervaloMinutos, 10, 1440);
        _salvarAuto.Enabled = false;
    }

    private void SalvarAutomatico()
    {
        _cfg.Acessos.Ativo = _auto.Checked;
        _cfg.Acessos.IntervaloMinutos = (int)_intervalo.Value;
        try { _cfg.SalvarPreferencias(); }
        catch (Exception ex) { MessageBox.Show(FindForm(), "Não consegui salvar: " + ex.Message, "Sincronização", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        _salvarAuto.Enabled = false;
        AdicionarLog(_auto.Checked ? $"Sincronização automática ligada (a cada {_intervalo.Value} min)." : "Sincronização automática desligada — use os botões desta tela.");
        AutomaticoAlterado?.Invoke(this, EventArgs.Empty);
    }

    // ---------------- Manual (PDF) ----------------

    private void EscolherPdf()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "PDF do relatório Hóspedes na Casa", Filter = "PDF (*.pdf)|*.pdf",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads",
        };
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK) _ = CarregarPdfAsync(dlg.FileName);
    }

    private void LimparPrevia()
    {
        _previaAtual = null;
        _previa.Text = "Nenhum arquivo escolhido.";
        _previa.ForeColor = Cinza;
        _btAplicar.Enabled = false;
        _btLimpar.Visible = false;
        _soltar.Visible = true;
    }

    private async Task CarregarPdfAsync(string arquivo)
    {
        LimparPrevia();
        _previa.Text = $"Lendo {Path.GetFileName(arquivo)}…";
        UseWaitCursor = true;
        try
        {
            var p = await Task.Run(() => Servico.PreverPdfAsync(arquivo, DateTime.Now));
            _previaAtual = p;
            var s = p.Simulacao;
            var linhas = new List<string>
            {
                $"📄 {Path.GetFileName(arquivo)}",
                p.GeradoEm is { } g ? $"Gerado no THEx em {g:dd/MM/yyyy HH:mm}" : "Data de geração não encontrada no PDF",
                $"{p.Reservas.Count} reserva(s) · {p.Hospedes} hóspede(s)",
                "",
                $"Ao aplicar: {s.Criados} voucher(s) novo(s) · {s.Atualizados} atualizado(s) · {s.Removidos} removido(s)",
            };
            linhas.AddRange(p.Avisos.Take(4).Select(a => "⚠ " + a));
            if (p.Avisos.Count > 4) linhas.Add($"⚠ … e mais {p.Avisos.Count - 4} aviso(s) (veja o registro)");
            if (p.Bloqueio is not null) linhas.Add("✖ " + p.Bloqueio);
            _previa.Text = string.Join("\n", linhas);
            _previa.ForeColor = p.Bloqueio is not null ? Vermelho : SystemColors.WindowText;
            foreach (var a in p.Avisos) AdicionarLog($"PDF: AVISO — {a}");
            AdicionarLog($"PDF {Path.GetFileName(arquivo)}: {p.Reservas.Count} reserva(s), {p.Hospedes} hóspede(s) · prévia: {s}" + (p.Bloqueio is null ? "" : " · NÃO PODE SER APLICADO"));
            _btAplicar.Enabled = p.PodeAplicar && UnifiCredencial.Configurado;
            if (p.PodeAplicar && !UnifiCredencial.Configurado) _previa.Text += "\n✖ UniFi não configurado (Acessos > Configurar UniFi).";
            _soltar.Visible = false;
            _btLimpar.Visible = true;
        }
        catch (Exception ex)
        {
            _previa.Text = "Não consegui usar este arquivo: " + (ex is BotThex.Core.Reports.ReportFormatException
                ? ex.Message + " Exporte o relatório Hóspedes na Casa em PDF no THEx."
                : ex.Message);
            _previa.ForeColor = Vermelho;
            AdicionarLog("PDF: " + _previa.Text);
        }
        finally { UseWaitCursor = false; }
    }

    private async Task AplicarAsync()
    {
        if (_previaAtual is not { PodeAplicar: true } p || AplicarPdf is null) return;
        var s = p.Simulacao;
        if (MessageBox.Show(FindForm(),
                $"Aplicar a sincronização com {Path.GetFileName(p.Arquivo)}?\n\n" +
                $"{s.Criados} voucher(s) novo(s), {s.Atualizados} atualizado(s), {s.Removidos} removido(s) no UniFi.",
                "Sincronização manual", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _btAplicar.Enabled = false;
        _btLimpar.Enabled = false;
        UseWaitCursor = true;
        try
        {
            var r = await AplicarPdf(p);
            AdicionarLog($"PDF aplicado: {r}");
            foreach (var a in r.Avisos) AdicionarLog($"AVISO — {a}");
            LimparPrevia();
            _previa.Text = $"✔ Sincronização aplicada: {r}.";
            _previa.ForeColor = r.Erros > 0 ? Laranja : Verde;
        }
        catch (Exception ex)
        {
            AdicionarLog("PDF: erro ao aplicar — " + ex.Message);
            MessageBox.Show(FindForm(), ex.Message, "Sincronização manual", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _btAplicar.Enabled = true;
        }
        finally { UseWaitCursor = false; _btLimpar.Enabled = true; }
    }
}
