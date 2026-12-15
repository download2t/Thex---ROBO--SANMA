using BotThex.Core.Config;
using BotThex.Core.Runner;

namespace BotThex.Tray;

/// <summary>Janela que mostra os passos: 1/13 ✔ Realizado, 2/13 ⟳ Executando, ...</summary>
internal sealed class ProgressForm : Form
{
    private static readonly Color Verde = Color.FromArgb(21, 128, 61);
    private static readonly Color Vermelho = Color.FromArgb(185, 28, 28);
    private static readonly Color Azul = Color.FromArgb(29, 78, 216);
    private static readonly Color Laranja = Color.FromArgb(194, 120, 3);
    private static readonly Color Cinza = Color.FromArgb(100, 116, 139);

    private readonly BotConfig _cfg;
    private readonly Label _titulo = new() { AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _etapa = new() { AutoSize = true, ForeColor = Cinza, Margin = new Padding(0, 0, 0, 8) };
    private readonly Label _contagem = new() { AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold), Anchor = AnchorStyles.Right, Margin = new Padding(12, 0, 0, 0) };
    private readonly ProgressBar _barra = new() { Dock = DockStyle.Fill, Height = 10, Margin = new Padding(0, 0, 0, 8) };
    private readonly ListView _lista = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        MultiSelect = false, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 10.5f),
    };
    private readonly TextBox _log = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
        Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(248, 250, 252), BorderStyle = BorderStyle.FixedSingle,
    };
    private readonly Button _btExecutar = new() { Text = "▶  Executar agora", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    private readonly Button _btCancelar = new() { Text = "Cancelar", AutoSize = true, Enabled = false, Padding = new Padding(8, 2, 8, 2) };
    private readonly Button _btPasta = new() { Text = "Abrir pasta de dados", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    private readonly Button _btManual = new() { Text = "Executar / enviar manualmente...", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    private readonly Button _btConfig = new() { Text = "Configurações...", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    private bool _fecharDeVerdade;

    public event EventHandler? ExecutarClicado;
    public event EventHandler? CancelarClicado;
    public event EventHandler? ManualClicado;
    public event EventHandler? ConfigClicado;

    public enum Pagina { Relatorios, Acessos }
    /// <summary>Menu lateral > Acessos (vouchers do Wi-Fi).</summary>
    public AcessosPanel Acessos { get; }
    public event Action<Pagina>? PaginaMudou;
    private readonly Panel _paginaRelatorios;
    private readonly Button _navRelatorios;
    private readonly Button _navAcessos;
    public Pagina PaginaAtual { get; private set; } = Pagina.Relatorios;

    public ProgressForm(BotConfig cfg)
    {
        _cfg = cfg;
        Text = "Robô THEx";
        Font = new Font("Segoe UI", 9.75f);
        Icon = Visual.Robo;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(1180, 720);
        MinimumSize = new Size(720, 480);
        BackColor = Color.White;
        ShowInTaskbar = true;
        PosicionarPertoDoRelogio();

        _lista.Columns.Add("#", 64);
        _lista.Columns.Add("Relatório", 190);
        _lista.Columns.Add("Status", 190);
        _lista.Columns.Add("Detalhe", 300);
        _lista.Resize += (_, _) => AjustarColunas();

        var cabecalho = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(0) };
        cabecalho.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        cabecalho.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var textos = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0) };
        textos.Controls.Add(_titulo);
        textos.Controls.Add(_etapa);
        cabecalho.Controls.Add(textos, 0, 0);
        cabecalho.Controls.Add(_contagem, 1, 0);
        cabecalho.Controls.Add(_barra, 0, 1);
        cabecalho.SetColumnSpan(_barra, 2);

        var botoes = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 8, 0, 0), WrapContents = true };
        botoes.Controls.AddRange(new Control[] { _btExecutar, _btManual, _btCancelar, _btConfig, _btPasta });
        _btManual.Click += (s, e) => ManualClicado?.Invoke(this, e);
        _btConfig.Click += (s, e) => ConfigClicado?.Invoke(this, e);
        _btExecutar.Click += (s, e) => ExecutarClicado?.Invoke(this, e);
        _btCancelar.Click += (s, e) => CancelarClicado?.Invoke(this, e);
        _btPasta.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe", $"\"{_cfg.PastaSaida}\"");

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 6, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(_lista);
        var logBox = new GroupBox { Text = "Registro", Dock = DockStyle.Fill, Padding = new Padding(6) };
        logBox.Controls.Add(_log);
        split.Panel2.Controls.Add(logBox);

        var raiz = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12) };
        raiz.Controls.Add(split);
        raiz.Controls.Add(botoes);
        raiz.Controls.Add(cabecalho);
        _paginaRelatorios = raiz;

        // Menu lateral: Relatórios (THEx → WebSanma) | Acessos (Wi-Fi)
        Acessos = new AcessosPanel(cfg) { Visible = false };
        var conteudo = new Panel { Dock = DockStyle.Fill };
        conteudo.Controls.Add(raiz);
        conteudo.Controls.Add(Acessos);
        var menu = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, Width = 176, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            BackColor = Color.FromArgb(15, 23, 42), Padding = new Padding(0, 14, 0, 0),
        };
        // Marca: ícone do robô (favicon) + nome
        var marca = new FlowLayoutPanel { AutoSize = false, Width = 176, Height = 46, WrapContents = false, Padding = new Padding(14, 4, 0, 8), Margin = new Padding(0) };
        marca.Controls.Add(new PictureBox
        {
            Image = Visual.Tamanho(32).ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Width = 28, Height = 28, Margin = new Padding(0, 2, 8, 0),
        });
        marca.Controls.Add(new Label
        {
            Text = "Robô THEx", AutoSize = true, ForeColor = Color.White, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Margin = new Padding(0, 5, 0, 0),
        });
        menu.Controls.Add(marca);
        _navRelatorios = ItemMenu("📄  Relatórios");
        _navAcessos = ItemMenu("📶  Acessos");
        menu.Controls.Add(_navRelatorios);
        menu.Controls.Add(_navAcessos);
        _navRelatorios.Click += (_, _) => MostrarPagina(Pagina.Relatorios);
        _navAcessos.Click += (_, _) => MostrarPagina(Pagina.Acessos);
        Controls.Add(conteudo);
        Controls.Add(menu);
        MostrarPagina(Pagina.Relatorios);

        Visual.DivisaoInferior(split, 180, 120);
        Load += (_, _) => AjustarColunas();
    }

    private static Button ItemMenu(string texto)
    {
        var b = new Button
        {
            Text = texto, Width = 176, Height = 42, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(14, 0, 0, 0), Margin = new Padding(0), ForeColor = Color.FromArgb(203, 213, 225),
            Font = new Font("Segoe UI", 10.5f), Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(30, 41, 59);
        return b;
    }

    public void MostrarPagina(Pagina p)
    {
        PaginaAtual = p;
        _paginaRelatorios.Visible = p == Pagina.Relatorios;
        Acessos.Visible = p == Pagina.Acessos;
        foreach (var (b, sel) in new[] { (_navRelatorios, p == Pagina.Relatorios), (_navAcessos, p == Pagina.Acessos) })
        {
            b.BackColor = sel ? Color.FromArgb(37, 99, 235) : Color.FromArgb(15, 23, 42);
            b.ForeColor = sel ? Color.White : Color.FromArgb(203, 213, 225);
            b.FlatAppearance.MouseOverBackColor = sel ? Color.FromArgb(37, 99, 235) : Color.FromArgb(30, 41, 59);
        }
        Text = p == Pagina.Relatorios ? "Robô THEx — Relatórios" : "Robô THEx — Acessos ao Wi-Fi";
        PaginaMudou?.Invoke(p);
    }

    private void PosicionarPertoDoRelogio()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        Location = new Point(Math.Max(area.Left, area.Right - Width - 12), Math.Max(area.Top, area.Bottom - Height - 12));
    }

    private void AjustarColunas()
    {
        if (_lista.Columns.Count < 4) return;
        var resto = _lista.ClientSize.Width - _lista.Columns[0].Width - _lista.Columns[1].Width - _lista.Columns[2].Width;
        _lista.Columns[3].Width = Math.Max(120, resto);
    }

    public void MostrarOcioso(DateTime? proxima, string fonte)
    {
        var ativos = _cfg.RelatoriosWebSanma.Where(r => r.Ativo).ToList();
        _titulo.Text = proxima is null ? "Robô THEx — automático desligado" : "Robô THEx — aguardando";
        _etapa.Text = (proxima is null ? "Só executa quando você mandar" : $"Próxima execução: {proxima:dd/MM/yyyy HH:mm} (dados de {proxima.Value.AddDays(-_cfg.DiasAtras):dd/MM})")
                      + $" · Fonte: {fonte}";
        _contagem.Text = $"0/{ativos.Count}";
        _barra.Maximum = Math.Max(1, ativos.Count);
        _barra.Value = 0;
        _lista.BeginUpdate();
        _lista.Items.Clear();
        for (var i = 0; i < ativos.Count; i++)
        {
            var it = new ListViewItem(new[] { $"{i + 1}/{ativos.Count}", ativos[i].Nome, "⏳ Aguardando", string.Join(", ", ativos[i].Setores) }) { ForeColor = Cinza };
            _lista.Items.Add(it);
        }
        _lista.EndUpdate();
    }

    public void Atualizar(RunSnapshot s, DateTime? proxima)
    {
        _titulo.Text = s.EmExecucao
            ? $"Executando — dados de {s.DataReferencia:dd/MM/yyyy}"
            : $"{s.Etapa} — dados de {s.DataReferencia:dd/MM/yyyy}";
        _etapa.Text = s.EmExecucao
            ? $"Início {s.Inicio:HH:mm:ss} · Agora: {s.Etapa}"
            : $"Executado em {s.Inicio:dd/MM HH:mm} · {s.Realizados} realizado(s), {s.Falhas} não realizado(s)"
              + (proxima is null ? (_cfg.ModoAutomatico ? "" : " · Automático desligado") : $" · Próxima: {proxima:dd/MM HH:mm}");
        _contagem.Text = $"{s.Finalizados}/{s.Total}";
        _contagem.ForeColor = s.Falhas > 0 ? Vermelho : s.EmExecucao ? Azul : Verde;
        _barra.Maximum = Math.Max(1, s.Total);
        _barra.Value = Math.Min(_barra.Maximum, s.Finalizados);
        _btExecutar.Enabled = _btManual.Enabled = _btConfig.Enabled = !s.EmExecucao;
        _btCancelar.Enabled = s.EmExecucao;

        _lista.BeginUpdate();
        if (_lista.Items.Count != s.Jobs.Count)
        {
            // Recria a lista quando muda a quantidade (ex.: tinha os 12 relatórios e a execução manual tem só 2).
            // Remover itens um a um deixava a ListView rolada para além do fim e as linhas não apareciam.
            _lista.Items.Clear();
            for (var i = 0; i < s.Jobs.Count; i++) _lista.Items.Add(new ListViewItem(new[] { "", "", "", "" }));
        }
        for (var i = 0; i < s.Jobs.Count; i++)
        {
            var j = s.Jobs[i];
            var (status, cor) = j.Estado switch
            {
                EstadoJob.Realizado => ("✔ Realizado", Verde),
                EstadoJob.Falhou => ("✖ Não realizado", Vermelho),
                EstadoJob.Executando => ($"⟳ Executando ({j.Tentativa}/{j.MaxTentativas})" + (j.Rodada > 1 ? $" · {j.Rodada}ª rodada" : ""), Azul),
                EstadoJob.Reenfileirado => ("↻ No fim da fila", Laranja),
                _ => ("⏳ Aguardando", Cinza),
            };
            var it = _lista.Items[i];
            it.SubItems[0].Text = $"{j.Ordem}/{s.Total}";
            it.SubItems[1].Text = j.Nome;
            it.SubItems[2].Text = status;
            it.SubItems[3].Text = j.Fim is null ? j.Detalhe : $"{j.Fim:HH:mm:ss} · {j.Detalhe}";
            it.ForeColor = cor;
            it.Font = j.Estado == EstadoJob.Executando ? new Font(_lista.Font, FontStyle.Bold) : _lista.Font;
        }
        _lista.EndUpdate();
    }

    public void AdicionarLog(string linha)
    {
        if (_log.TextLength > 200_000) _log.Clear();
        _log.AppendText(linha + Environment.NewLine);
    }

    public void LimparLog() => _log.Clear();

    /// <summary>Substitui o registro inteiro (execução de outro processo, lida do progresso.json).</summary>
    public void DefinirLog(IReadOnlyList<string> linhas)
    {
        _log.Text = string.Join(Environment.NewLine, linhas) + (linhas.Count > 0 ? Environment.NewLine : "");
        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    public void FecharDeVerdade()
    {
        _fecharDeVerdade = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // O X só esconde: o robô continua na bandeja
        if (!_fecharDeVerdade && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }
}
