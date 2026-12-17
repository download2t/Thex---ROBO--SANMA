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
    // Ações de Relatórios: ficam no menu lateral (segundo nível), não na página
    private const int LarguraMenu = 196;
    private static readonly Color FundoMenu = Color.FromArgb(15, 23, 42);
    private static readonly Color FundoSubmenu = Color.FromArgb(11, 17, 32);
    private readonly Button _btExecutar = SubItem("▶   Executar agora");
    private readonly Button _btManual = SubItem("⇄   Executar / enviar...");
    private readonly Button _btCancelar = SubItem("■   Cancelar execução");
    private readonly Button _btConfig = SubItem("⚙   Configurações");
    private readonly Button _btPasta = SubItem("📁  Pasta de dados");
    private readonly FlowLayoutPanel _subRelatorios = Submenu();
    private readonly FlowLayoutPanel _subAcessos = Submenu();
    private readonly Button _btSincronizar = SubItem("⟳   Sincronização");
    private bool _fecharDeVerdade;

    public event EventHandler? ExecutarClicado;
    public event EventHandler? CancelarClicado;
    public event EventHandler? ManualClicado;
    public event EventHandler? ConfigClicado;

    public enum Pagina { Relatorios, Acessos, Historico, Sincronizacao }
    /// <summary>Acessos > Sincronização (automática pelo THEx ou manual com o PDF).</summary>
    public SincronizacaoPanel Sincronizacao { get; }
    /// <summary>Menu lateral > Histórico (entradas e saídas de vouchers).</summary>
    public HistoricoPanel Historico { get; }
    private readonly Button _navHistorico;
    private readonly FlowLayoutPanel _subHistorico = Submenu();
    private readonly Label _usuario = new()
    {
        AutoSize = false, Width = LarguraMenu, Height = 40, ForeColor = Color.FromArgb(203, 213, 225), Padding = new Padding(16, 4, 4, 0),
        Font = new Font("Segoe UI", 9f), TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Top,
    };
    /// <summary>Clicou em "Sair" no rodapé do menu (encerra a sessão).</summary>
    public event EventHandler? SairClicado;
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
        Centralizar();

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

        _btCancelar.Visible = false;
        _btCancelar.ForeColor = Color.FromArgb(252, 165, 165);
        _subRelatorios.Controls.AddRange([_btExecutar, _btManual, _btCancelar, _btConfig, _btPasta]);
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
        raiz.Controls.Add(cabecalho);
        _paginaRelatorios = raiz;

        // Menu lateral: Relatórios (THEx → WebSanma) | Acessos (Wi-Fi)
        Acessos = new AcessosPanel(cfg) { Visible = false };
        Historico = new HistoricoPanel(cfg) { Visible = false };
        Sincronizacao = new SincronizacaoPanel(cfg) { Visible = false };
        var conteudo = new Panel { Dock = DockStyle.Fill };
        conteudo.Controls.Add(raiz);
        conteudo.Controls.Add(Acessos);
        conteudo.Controls.Add(Historico);
        conteudo.Controls.Add(Sincronizacao);
        var menu = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            BackColor = FundoMenu, Padding = new Padding(0, 14, 0, 0),
        };
        // Marca: ícone do robô (favicon) + nome
        var marca = new FlowLayoutPanel { AutoSize = false, Width = LarguraMenu, Height = 46, WrapContents = false, Padding = new Padding(14, 4, 0, 8), Margin = new Padding(0) };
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
        // Ações de Acessos
        var btFuncionario = SubItem("＋  Novo funcionário");
        var btImportar = SubItem("⇪   Importar planilha");
        var btConexoes = SubItem("↻   Atualizar conexões");
        var btUnifi = SubItem("⚙   Configurar UniFi");
        _subAcessos.Controls.AddRange([_btSincronizar, btFuncionario, btImportar, btConexoes, btUnifi]);
        _btSincronizar.Click += (_, _) => MostrarPagina(Pagina.Sincronizacao);
        btFuncionario.Click += (_, _) => Acessos.NovoFuncionario();
        btImportar.Click += (_, _) => Acessos.ImportarPlanilha();
        btConexoes.Click += async (_, _) => { btConexoes.Enabled = false; try { await Acessos.AtualizarConexoesAsync(); } finally { btConexoes.Enabled = true; } };
        btUnifi.Click += (_, _) => Acessos.Configurar();
        Acessos.OcupadoMudou += (_, _) =>
        {
            _btSincronizar.Text = Acessos.Ocupado ? "⟳   Sincronizando..." : "⟳   Sincronização";
        };

        menu.Controls.Add(_navRelatorios);
        menu.Controls.Add(_subRelatorios);
        menu.Controls.Add(_navAcessos);
        menu.Controls.Add(_subAcessos);

        // Histórico de vouchers (painel de entradas e saídas)
        _navHistorico = ItemMenu("📈  Histórico");
        var btHistAtualizar = SubItem("↻   Atualizar");
        var btHistExportar = SubItem("⇩   Exportar CSV");
        _subHistorico.Controls.AddRange([btHistAtualizar, btHistExportar]);
        btHistAtualizar.Click += (_, _) => Historico.Recarregar();
        btHistExportar.Click += (_, _) => Historico.ExportarCsv();
        _navHistorico.Click += (_, _) => MostrarPagina(Pagina.Historico);
        menu.Controls.Add(_navHistorico);
        menu.Controls.Add(_subHistorico);

        // Rodapé do menu: quem está logado + Sair
        var sair = SubItem("⏻   Sair");
        sair.BackColor = FundoMenu;
        sair.Dock = DockStyle.Top;
        sair.Click += (s, e) => SairClicado?.Invoke(this, e);
        var rodapeMenu = new Panel { Dock = DockStyle.Bottom, Height = 86, BackColor = FundoMenu, Padding = new Padding(0, 0, 0, 8) };
        rodapeMenu.Controls.Add(sair);
        rodapeMenu.Controls.Add(_usuario);
        rodapeMenu.Controls.Add(new Label { Dock = DockStyle.Top, Height = 1, BackColor = Color.FromArgb(30, 41, 59) });
        var lateral = new Panel { Dock = DockStyle.Left, Width = LarguraMenu, BackColor = FundoMenu };
        lateral.Controls.Add(menu);
        lateral.Controls.Add(rodapeMenu);
        AtualizarUsuario();
        Sessao.Mudou += AtualizarUsuario;
        _navRelatorios.Click += (_, _) => MostrarPagina(Pagina.Relatorios);
        _navAcessos.Click += (_, _) => MostrarPagina(Pagina.Acessos);
        Controls.Add(conteudo);
        Controls.Add(lateral);
        MostrarPagina(Pagina.Relatorios);

        Visual.DivisaoInferior(split, 180, 120);
        Load += (_, _) => AjustarColunas();
    }

    private static Button ItemMenu(string texto)
    {
        var b = new Button
        {
            Text = texto, Width = LarguraMenu, Height = 42, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(14, 0, 0, 0), Margin = new Padding(0), ForeColor = Color.FromArgb(203, 213, 225),
            Font = new Font("Segoe UI", 10.5f), Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(30, 41, 59);
        return b;
    }

    private void AtualizarUsuario()
    {
        if (InvokeRequired) { BeginInvoke(AtualizarUsuario); return; }
        _usuario.Text = Sessao.Atual is { } u ? $"👤  {u.Nome}\n      {u.Perfil} · {u.Login}" : "👤  Não conectado";
    }

    /// <summary>Item de segundo nível do menu lateral (ação da seção aberta).</summary>
    private static Button SubItem(string texto)
    {
        var b = new Button
        {
            Text = texto, Width = LarguraMenu, Height = 34, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(30, 0, 0, 0), Margin = new Padding(0), ForeColor = Color.FromArgb(203, 213, 225), BackColor = FundoSubmenu,
            Font = new Font("Segoe UI", 9.5f), Cursor = Cursors.Hand, UseMnemonic = false,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(30, 41, 59);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(51, 65, 85);
        // Desabilitado: o Windows pinta o texto em cinza claro demais sobre o fundo escuro
        b.EnabledChanged += (_, _) => b.ForeColor = b.Enabled ? Color.FromArgb(203, 213, 225) : Color.FromArgb(71, 85, 105);
        return b;
    }

    private static FlowLayoutPanel Submenu() => new()
    {
        AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, 6),
        Padding = new Padding(0, 4, 0, 4), BackColor = FundoSubmenu, Width = LarguraMenu,
    };

    public void MostrarPagina(Pagina p)
    {
        PaginaAtual = p;
        _subRelatorios.Visible = p == Pagina.Relatorios;
        _subAcessos.Visible = p is Pagina.Acessos or Pagina.Sincronizacao;
        Sincronizacao.Visible = p == Pagina.Sincronizacao;
        // Sub-item da página aberta fica destacado
        _btSincronizar.BackColor = p == Pagina.Sincronizacao ? Color.FromArgb(30, 58, 138) : FundoSubmenu;
        _btSincronizar.ForeColor = p == Pagina.Sincronizacao ? Color.White : Color.FromArgb(203, 213, 225);
        _subHistorico.Visible = p == Pagina.Historico;
        Historico.Visible = p == Pagina.Historico;
        if (p == Pagina.Historico) Historico.Recarregar();
        _paginaRelatorios.Visible = p == Pagina.Relatorios;
        Acessos.Visible = p == Pagina.Acessos;
        foreach (var (b, sel) in new[] { (_navRelatorios, p == Pagina.Relatorios), (_navAcessos, p is Pagina.Acessos or Pagina.Sincronizacao), (_navHistorico, p == Pagina.Historico) })
        {
            b.BackColor = sel ? Color.FromArgb(37, 99, 235) : FundoMenu;
            b.ForeColor = sel ? Color.White : Color.FromArgb(203, 213, 225);
            b.FlatAppearance.MouseOverBackColor = sel ? Color.FromArgb(37, 99, 235) : Color.FromArgb(30, 41, 59);
        }
        Text = p switch
        {
            Pagina.Relatorios => "Robô THEx — Relatórios", Pagina.Acessos => "Robô THEx — Acessos ao Wi-Fi",
            Pagina.Sincronizacao => "Robô THEx — Sincronização dos acessos", _ => "Robô THEx — Histórico de vouchers",
        };
        PaginaMudou?.Invoke(p);
    }

    /// <summary>Centraliza na tela onde está o mouse (a do ícone da bandeja), sem passar do tamanho da tela.</summary>
    public void Centralizar()
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        if (Width > area.Width) Width = area.Width;
        if (Height > area.Height) Height = area.Height;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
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
        _btCancelar.Enabled = _btCancelar.Visible = s.EmExecucao;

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
