using BotThex.Core.Acessos;
using BotThex.Core.Config;
using BotThex.Core.Pdf;

namespace BotThex.Tray;

/// <summary>
/// Menu lateral > Acessos: quem tem voucher do Wi-Fi (hóspedes por reserva, funcionários por setor),
/// com busca, filtros, dispositivos conectados e histórico de cada acesso.
/// </summary>
internal sealed class AcessosPanel : UserControl
{
    private static readonly Color Verde = Color.FromArgb(21, 128, 61);
    private static readonly Color Vermelho = Color.FromArgb(185, 28, 28);
    private static readonly Color Cinza = Color.FromArgb(100, 116, 139);
    private static readonly Color Azul = Color.FromArgb(29, 78, 216);

    private readonly BotConfig _cfg;
    private AcessosServico? _servico;

    private readonly Label _titulo = new() { Text = "Acessos ao Wi-Fi", AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Cinza, Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _resumo = new() { AutoSize = true, ForeColor = Cinza, Margin = new Padding(0, 0, 0, 8) };
    private readonly TextBox _busca = new() { Width = 300, PlaceholderText = "Nome, identificação, reserva, UH, voucher, setor, função, matrícula ou CPF" };
    private readonly ComboBox _tipo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly ComboBox _situacao = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly CheckBox _soConectados = new() { Text = "Só conectados agora", AutoSize = true, Margin = new Padding(8, 6, 3, 3) };
    private readonly ListView _lista = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, CheckBoxes = true,
        BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 10f), ShowGroups = true,
    };
    private readonly Label _detalhe = new() { AutoSize = true, MaximumSize = new Size(900, 0), Margin = new Padding(0, 0, 0, 6) };
    private readonly ListView _dispositivos = NovaLista();
    private readonly ListView _historico = NovaLista();
    private readonly TextBox _log = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
        Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(248, 250, 252), BorderStyle = BorderStyle.FixedSingle,
    };
    private readonly CheckBox _marcarTodos = new() { Text = "Marcar todos", AutoSize = true, Margin = new Padding(3, 7, 10, 3) };
    /// <summary>Ids marcados nas caixinhas (sobrevive à busca/filtro).</summary>
    private readonly HashSet<long> _marcados = new();
    private bool _reconstruindo;
    private bool _atualizando;
    private readonly Button _btCopiar = Botao("Copiar voucher");
    private readonly Button _btTrocar = Botao("Trocar voucher...");
    private readonly Button _btDesativar = Botao("Desativar...");
    private readonly Button _btImprimir = Botao("🖨  Imprimir...");
    private readonly Button _btImprimirGrupo = Botao("Imprimir reserva");

    private List<Acesso> _todos = new();
    private Dictionary<long, int> _conectados = new();

    public event EventHandler? SincronizarClicado;
    /// <summary>Sincronização em andamento (o menu lateral desabilita "Sincronizar agora").</summary>
    public bool Ocupado { get; private set; }
    public event EventHandler? OcupadoMudou;
    public event EventHandler? ConfigurarClicado;
    /// <summary>Ação manual terminou (funcionário criado, voucher trocado...): a bandeja atualiza os dados.</summary>
    public event EventHandler? Alterado;

    public AcessosPanel(BotConfig cfg)
    {
        _cfg = cfg;
        Dock = DockStyle.Fill;
        BackColor = Color.White;

        _tipo.Items.AddRange(["Todos", "Hóspedes", "Funcionários"]);
        _tipo.SelectedIndex = 0;
        _situacao.Items.AddRange(["Ativos", "Removidos", "Todos"]);
        _situacao.SelectedIndex = 0;

        foreach (var (t, w) in new[] { ("Nome", 190), ("Identificação", 140), ("UH", 55), ("Voucher", 110), ("Chegada", 80), ("Partida / validade", 115), ("Remove em", 85), ("Situação", 90), ("Conectados", 85) })
            _lista.Columns.Add(t, w);
        _dispositivos.Columns.Add("Dispositivo", 180); _dispositivos.Columns.Add("MAC", 140); _dispositivos.Columns.Add("IP", 110);
        _dispositivos.Columns.Add("Início", 120); _dispositivos.Columns.Add("Último visto / fim", 140);
        _historico.Columns.Add("Quando", 120); _historico.Columns.Add("Usuário", 100); _historico.Columns.Add("Ação", 150); _historico.Columns.Add("Detalhe", 480);

        // Cabeçalho + barra de ações + filtros
        var textos = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Top, Margin = new Padding(0) };
        textos.Controls.AddRange([_titulo, _status, _resumo]);
        var filtros = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 6, 0, 6) };
        // Cada rótulo fica junto do seu campo: em janela estreita o par inteiro passa para a linha de baixo
        static FlowLayoutPanel Par(Control rotulo, Control campo)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 8, 0) };
            p.Controls.Add(rotulo); p.Controls.Add(campo);
            return p;
        }
        filtros.Controls.Add(Par(Rotulo("Buscar:"), _busca));
        filtros.Controls.Add(Par(Rotulo("Tipo:"), _tipo));
        filtros.Controls.Add(Par(Rotulo("Situação:"), _situacao));
        filtros.Controls.Add(_soConectados);

        // Detalhe do selecionado
        var acoesItem = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0) };
        acoesItem.Controls.AddRange([_marcarTodos, _btImprimir, _btImprimirGrupo, _btCopiar, _btTrocar, _btDesativar]);
        var abas = new TabControl { Dock = DockStyle.Fill };
        abas.TabPages.Add(Aba("Dispositivos", _dispositivos));
        abas.TabPages.Add(Aba("Histórico", _historico));
        abas.TabPages.Add(Aba("Registro da sincronização", _log));
        var detalhe = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0) };
        detalhe.Controls.Add(abas);
        detalhe.Controls.Add(acoesItem);
        detalhe.Controls.Add(_detalhe);
        _detalhe.Dock = DockStyle.Top;

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 6, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(_lista);
        split.Panel2.Controls.Add(detalhe);

        var raiz = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12) };
        raiz.Controls.Add(split);
        raiz.Controls.Add(filtros);
        raiz.Controls.Add(textos);
        Controls.Add(raiz);
        Visual.DivisaoInferior(split, 250, 140);

        var atraso = new System.Windows.Forms.Timer { Interval = 300 };
        atraso.Tick += (_, _) => { atraso.Stop(); Filtrar(); };
        _busca.TextChanged += (_, _) => { atraso.Stop(); atraso.Start(); };
        _tipo.SelectedIndexChanged += (_, _) => Filtrar();
        _situacao.SelectedIndexChanged += (_, _) => Recarregar();
        _soConectados.CheckedChanged += (_, _) => Filtrar();
        _lista.SelectedIndexChanged += (_, _) => MostrarSelecionado();

        _lista.ItemChecked += (_, e) =>
        {
            if (_reconstruindo || e.Item.Tag is not Acesso a) return;
            if (e.Item.Checked) _marcados.Add(a.Id); else _marcados.Remove(a.Id);
            MostrarSelecionado();
        };
        _marcarTodos.CheckedChanged += (_, _) =>
        {
            if (_reconstruindo) return;
            _reconstruindo = true;
            _lista.BeginUpdate();
            foreach (ListViewItem i in _lista.Items)
                if (i.Tag is Acesso a)
                {
                    i.Checked = _marcarTodos.Checked;
                    if (_marcarTodos.Checked) _marcados.Add(a.Id); else _marcados.Remove(a.Id);
                }
            _lista.EndUpdate();
            _reconstruindo = false;
            MostrarSelecionado();
        };
        _btCopiar.Click += (_, _) => { if (Selecionado() is { VoucherCodigo: not null } a) Clipboard.SetText(a.CodigoFormatado); };
        _btTrocar.Click += async (_, _) => await TrocarAsync();
        _btDesativar.Click += async (_, _) => await DesativarAsync();
        _btImprimir.Click += (_, _) => ImprimirSelecionados();
        _btImprimirGrupo.Click += (_, _) => ImprimirGrupo();

        // Botão direito na lista
        var menu = new ContextMenuStrip();
        var mImprimir = menu.Items.Add("Imprimir voucher(s) selecionado(s)...", null, (_, _) => ImprimirSelecionados());
        var mGrupo = menu.Items.Add("Imprimir a reserva inteira...", null, (_, _) => ImprimirGrupo());
        var mCopiar = menu.Items.Add("Copiar voucher", null, (_, _) => _btCopiar.PerformClick());
        menu.Opening += (_, e) =>
        {
            if (_lista.SelectedItems.Count == 0 && _marcados.Count == 0) { e.Cancel = true; return; }
            mImprimir.Text = _btImprimir.Text.Replace("🖨  ", "");
            mGrupo.Text = _btImprimirGrupo.Text + "...";
            mImprimir.Enabled = _btImprimir.Enabled; mGrupo.Enabled = _btImprimirGrupo.Enabled; mCopiar.Enabled = _btCopiar.Enabled;
        };
        _lista.ContextMenuStrip = menu;
        _lista.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.P) { ImprimirSelecionados(); e.Handled = true; }
            if (e.Control && e.KeyCode == Keys.A) { foreach (ListViewItem i in _lista.Items) i.Selected = true; e.Handled = true; }
        };
        MostrarSelecionado();
    }

    private AcessosServico Servico => _servico ??= new AcessosServico(_cfg, AdicionarLog);

    // ---------------- Estado vindo da bandeja ----------------

    public void DefinirStatus(string texto, bool ocupado)
    {
        _status.Text = texto;
        if (Ocupado == ocupado) return;
        Ocupado = ocupado;
        OcupadoMudou?.Invoke(this, EventArgs.Empty);
    }

    public void AdicionarLog(string linha)
    {
        if (InvokeRequired) { BeginInvoke(() => AdicionarLog(linha)); return; }
        if (_log.TextLength > 200_000) _log.Clear();
        _log.AppendText((linha.Length > 9 && linha[2] == ':' ? linha : $"{DateTime.Now:HH:mm:ss} {linha}") + Environment.NewLine);
    }

    /// <summary>Relê o registro local (rápido; não fala com o UniFi).</summary>
    public void Recarregar()
    {
        try
        {
            var db = Servico.Db;
            _todos = _situacao.SelectedIndex switch
            {
                0 => db.Ativos(),
                1 => db.Listar("status = $s", ("$s", StatusAcesso.Removido)),
                _ => db.Listar(),
            };
            _conectados = db.ConectadosAgora();
            var ativos = _situacao.SelectedIndex == 0 ? _todos : db.Ativos();
            var hosp = ativos.Count(a => a.Tipo == TipoAcesso.Hospede);
            var func = ativos.Count(a => a.Tipo == TipoAcesso.Funcionario);
            _resumo.Text = $"{hosp} hóspede(s) em {ativos.Where(a => a.Tipo == TipoAcesso.Hospede).Select(a => a.Reserva).Distinct().Count()} reserva(s) · " +
                           $"{func} funcionário(s) · {_conectados.Values.Sum()} dispositivo(s) conectado(s) agora";
        }
        catch (Exception ex) { _resumo.Text = $"Não consegui ler o registro de acessos: {ex.Message}"; _todos = new(); }
        Filtrar();
    }

    // ---------------- Ações do menu lateral ----------------

    public void Sincronizar() => SincronizarClicado?.Invoke(this, EventArgs.Empty);
    public void Configurar() => ConfigurarClicado?.Invoke(this, EventArgs.Empty);

    /// <summary>Consulta no UniFi quem está conectado agora e relê o registro.</summary>
    public async Task AtualizarConexoesAsync()
    {
        if (!UnifiCredencial.Configurado) { Recarregar(); return; }
        if (_atualizando) return;
        _atualizando = true;
        try
        {
            var (ok, sem) = await Task.Run(() => Servico.ColetarConexoesAsync());
            AdicionarLog($"Conexões: {ok} dispositivo(s) em vouchers do robô" + (sem > 0 ? $" · {sem} convidado(s) sem voucher reconhecido" : ""));
        }
        catch (Exception ex) { AdicionarLog($"Conexões: erro ao consultar o UniFi — {ex.Message}"); }
        finally { _atualizando = false; Recarregar(); }
    }

    // ---------------- Lista ----------------

    private void Filtrar()
    {
        var termo = Norm(_busca.Text);
        var digitos = new string(_busca.Text.Where(char.IsDigit).ToArray());
        var itens = _todos.Where(a =>
            (_tipo.SelectedIndex == 0 || (_tipo.SelectedIndex == 1) == (a.Tipo == TipoAcesso.Hospede)) &&
            (!_soConectados.Checked || _conectados.ContainsKey(a.Id)) &&
            (termo.Length == 0 || Norm($"{a.NomeCompleto} {a.Identificacao} {a.Reserva} {a.Uh} {a.Setor} {a.Funcao} {a.VoucherCodigo}").Contains(termo)
             || (a.Matricula is not null && Norm(a.Matricula) == termo)
             || (digitos.Length >= 4 && ((a.VoucherCodigo ?? "").Contains(digitos) || new string((a.Documento ?? "").Where(char.IsDigit).ToArray()).Contains(digitos)))))
            .ToList();

        var selecionado = Selecionado()?.Id;
        _reconstruindo = true;
        _lista.BeginUpdate();
        _lista.Items.Clear();
        _lista.Groups.Clear();
        var grupos = new Dictionary<string, ListViewGroup>();
        foreach (var a in itens.OrderBy(a => a.Tipo).ThenBy(a => a.Tipo == TipoAcesso.Hospede ? a.Reserva : a.Setor).ThenBy(a => a.Sobrenome).ThenBy(a => a.Nome))
        {
            var chave = a.Tipo == TipoAcesso.Hospede ? "R|" + a.Reserva : "F|" + a.Setor;
            if (!grupos.TryGetValue(chave, out var g))
            {
                var n = itens.Count(x => (x.Tipo == TipoAcesso.Hospede ? "R|" + x.Reserva : "F|" + x.Setor) == chave);
                g = new ListViewGroup(chave, a.Tipo == TipoAcesso.Hospede
                    ? $"Reserva {a.Reserva} · UH {a.Uh} · {n} hóspede(s)"
                    : $"Funcionários · {a.Setor} · {n} pessoa(s)");
                grupos[chave] = g;
                _lista.Groups.Add(g);
            }
            var con = _conectados.GetValueOrDefault(a.Id);
            var it = new ListViewItem(new[]
            {
                a.NomeCompleto, a.Identificacao, a.Uh ?? "", a.CodigoFormatado,
                a.Chegada?.ToString("dd/MM") ?? a.CriadoEm.ToString("dd/MM"),
                a.Tipo == TipoAcesso.Hospede ? a.Partida?.ToString("dd/MM") ?? "" : $"até {a.RemoverEm:dd/MM/yy}",
                a.EstaAtivo ? a.RemoverEm?.ToString(a.Tipo == TipoAcesso.Funcionario ? "dd/MM/yy" : "dd/MM") ?? "" : a.RemovidoEm?.ToString("dd/MM HH:mm") ?? "",
                a.EstaAtivo ? "Ativo" : "Removido",
                con > 0 ? $"● {con}" : "",
            }, g) { Tag = a, ForeColor = !a.EstaAtivo ? Cinza : con > 0 ? Verde : SystemColors.WindowText };
            it.Checked = _marcados.Contains(a.Id);
            _lista.Items.Add(it);
            if (a.Id == selecionado) it.Selected = true;
        }
        _lista.EndUpdate();
        _marcarTodos.Checked = _lista.Items.Count > 0 && _lista.Items.Cast<ListViewItem>().All(i => i.Checked);
        _reconstruindo = false;
        MostrarSelecionado();
    }

    private Acesso? Selecionado() => _lista.SelectedItems.Count > 0 ? _lista.SelectedItems[0].Tag as Acesso : null;

    private void MostrarSelecionado()
    {
        var a = Selecionado();
        var varios = _lista.SelectedItems.Count > 1;
        _btCopiar.Enabled = a?.VoucherCodigo is not null && !varios;
        _btTrocar.Enabled = _btDesativar.Enabled = a is { EstaAtivo: true } && !varios && UnifiCredencial.Configurado;
        var marcados = Marcados().Count;
        var imprimiveis = ParaImprimir().Count;
        _btImprimir.Enabled = imprimiveis > 0;
        _btImprimir.Text = marcados > 0 ? $"🖨  Imprimir {imprimiveis} marcado(s)..." : imprimiveis > 1 ? $"🖨  Imprimir {imprimiveis}..." : "🖨  Imprimir...";
        if (marcados > 0 && !varios)
        {
            _detalhe.ForeColor = Azul;
            _detalhe.Text = $"{marcados} marcado(s) para imprimir ({imprimiveis} ativo(s) com voucher). Clique em \"Imprimir marcados\" ou desmarque em \"Marcar todos\".";
            if (a is null) { _dispositivos.Items.Clear(); _historico.Items.Clear(); _btCopiar.Enabled = false; return; }
        }
        _btImprimirGrupo.Text = a?.Tipo == TipoAcesso.Funcionario ? "Imprimir setor" : "Imprimir reserva";
        _btImprimirGrupo.Enabled = a is not null && DoGrupo(a).Count > 0;
        if (varios)
        {
            _dispositivos.Items.Clear();
            _historico.Items.Clear();
            _detalhe.ForeColor = SystemColors.WindowText;
            _detalhe.Text = $"{_lista.SelectedItems.Count} acessos selecionados ({imprimiveis} ativo(s) com voucher para imprimir).";
            return;
        }
        _dispositivos.Items.Clear();
        _historico.Items.Clear();
        if (a is null) { _detalhe.Text = "Selecione um acesso para ver o voucher, os dispositivos e o histórico."; _detalhe.ForeColor = Cinza; return; }

        _detalhe.ForeColor = SystemColors.WindowText;
        _detalhe.Text = a.Tipo == TipoAcesso.Hospede
            ? $"{a.NomeCompleto}  ·  {a.Identificacao}  ·  Reserva {a.Reserva}  ·  UH {a.Uh}  ·  {a.Chegada:dd/MM} a {a.Partida:dd/MM}  ·  Voucher {a.CodigoFormatado}" +
              (a.EstaAtivo ? $"  ·  removido em {a.RemoverEm:dd/MM}" : $"  ·  removido {a.RemovidoEm:dd/MM HH:mm} ({a.Motivo})")
            : $"{a.NomeCompleto}  ·  {a.Identificacao}  ·  {a.Setor}" + (a.Funcao is null ? "" : $" ({a.Funcao})") +
              (a.Matricula is null ? "" : $"  ·  Matrícula {a.Matricula}") + (a.Documento is null ? "  ·  sem CPF" : $"  ·  Doc. {a.DocumentoMascarado}") + $"  ·  Voucher {a.CodigoFormatado}" +
              (a.EstaAtivo ? $"  ·  válido até {a.RemoverEm:dd/MM/yyyy}" : $"  ·  removido {a.RemovidoEm:dd/MM HH:mm} ({a.Motivo})") + $"  ·  cadastrado por {a.CriadoPor}";
        try
        {
            foreach (var c in Servico.Db.Conexoes(a.Id))
                _dispositivos.Items.Add(new ListViewItem(new[] { c.Dispositivo, c.Mac, c.Ip, c.Inicio.ToString("dd/MM HH:mm"), c.Fim is null ? $"conectado · {c.UltimoVisto:HH:mm}" : c.Fim.Value.ToString("dd/MM HH:mm") })
                    { ForeColor = c.Fim is null ? Verde : SystemColors.WindowText });
            foreach (var e in Servico.Db.Eventos(a.Id))
                _historico.Items.Add(new ListViewItem(new[] { e.Quando.ToString("dd/MM/yy HH:mm"), e.Usuario, e.Acao, e.Detalhe }));
        }
        catch (Exception ex) { _detalhe.Text += $"\nErro ao ler histórico: {ex.Message}"; }
    }

    // ---------------- Ações ----------------

    // ---------------- Impressão ----------------

    private static bool Imprimivel(Acesso a) => a.EstaAtivo && !string.IsNullOrEmpty(a.VoucherCodigo);

    private List<Acesso> Marcados() => _todos.Where(a => _marcados.Contains(a.Id)).ToList();

    /// <summary>O que o botão Imprimir imprime: os marcados nas caixinhas; sem marcados, as linhas selecionadas.</summary>
    private List<Acesso> ParaImprimir() =>
        (_marcados.Count > 0 ? Marcados() : _lista.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<Acesso>().ToList())
        .Where(Imprimivel).OrderBy(a => a.Tipo).ThenBy(a => a.Tipo == TipoAcesso.Hospede ? a.Reserva : a.Setor).ThenBy(a => a.Sobrenome).ThenBy(a => a.Nome).ToList();

    /// <summary>Todos os ativos da mesma reserva (hóspede) ou do mesmo setor (funcionário), mesmo os escondidos pelo filtro.</summary>
    private List<Acesso> DoGrupo(Acesso a)
    {
        try
        {
            return Servico.Db.Ativos(a.Tipo)
                .Where(x => Imprimivel(x) && (a.Tipo == TipoAcesso.Hospede ? x.Reserva == a.Reserva : string.Equals(x.Setor, a.Setor, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(x => x.Sobrenome).ThenBy(x => x.Nome).ToList();
        }
        catch { return new(); }
    }

    private void ImprimirSelecionados()
    {
        var lista = ParaImprimir();
        if (lista.Count == 0) return;
        Imprimir(lista, lista.Count == 1 ? lista[0].NomeCompleto : _marcados.Count > 0 ? $"{lista.Count} marcados" : $"{lista.Count} selecionados");
    }

    private void ImprimirGrupo()
    {
        if (Selecionado() is not { } a) return;
        var lista = DoGrupo(a);
        if (lista.Count == 0) return;
        Imprimir(lista, a.Tipo == TipoAcesso.Hospede ? $"reserva {a.Reserva} (UH {a.Uh})" : $"setor {a.Setor}");
    }

    private void Imprimir(List<Acesso> lista, string descricao)
    {
        using var f = new ImprimirVouchersForm(_cfg, Servico, lista, descricao);
        f.ShowDialog(FindForm());
        if (f.Impressos > 0) { AdicionarLog($"Impressos {f.Impressos} voucher(s): {descricao}"); MostrarSelecionado(); }
    }

    public void NovoFuncionario()
    {
        if (!UnifiCredencial.Configurado) { ConfigurarClicado?.Invoke(this, EventArgs.Empty); return; }
        using var f = new FuncionarioForm(Servico, _cfg.Acessos.ValidadeFuncionarioDias, _cfg);
        f.ShowDialog(FindForm());
        if (f.Criado is null) return;
        AdicionarLog($"Funcionário cadastrado: {f.Criado.Identificacao} ({f.Criado.Setor}) · voucher {f.Criado.CodigoFormatado}");
        Recarregar();
        Alterado?.Invoke(this, EventArgs.Empty);
    }

    public void ImportarPlanilha()
    {
        if (!UnifiCredencial.Configurado) { ConfigurarClicado?.Invoke(this, EventArgs.Empty); return; }
        using var f = new ImportarFuncionariosForm(Servico, _cfg.Acessos.ValidadeFuncionarioDias, cfg: _cfg);
        f.ShowDialog(FindForm());
        if (f.Importados == 0) return;
        AdicionarLog($"Planilha importada: {f.Importados} funcionário(s) com voucher novo.");
        Recarregar();
        Alterado?.Invoke(this, EventArgs.Empty);
    }

    private async Task TrocarAsync()
    {
        if (Selecionado() is not { EstaAtivo: true } a) return;
        var motivo = Perguntar("Trocar voucher",
            $"Gerar um código novo para {a.NomeCompleto} ({a.Identificacao})?\nO código atual ({a.CodigoFormatado}) deixa de funcionar e os dispositivos conectados com ele caem." +
            (a.Tipo == TipoAcesso.Funcionario ? $"\nA validade é renovada por {_cfg.Acessos.ValidadeFuncionarioDias} dias." : ""),
            "Motivo (ex.: código vazado, pedido do hóspede):");
        if (motivo is null) return;
        await Acao(async () =>
        {
            var novo = await Servico.TrocarVoucherAsync(a.Id, motivo);
            AdicionarLog($"Voucher trocado: {novo.Identificacao} · novo código {novo.CodigoFormatado}");
            MessageBox.Show(FindForm(), $"Novo código de {novo.NomeCompleto}:\n\n{novo.CodigoFormatado}", "Voucher trocado", MessageBoxButtons.OK, MessageBoxIcon.Information);
        });
    }

    private async Task DesativarAsync()
    {
        if (Selecionado() is not { EstaAtivo: true } a) return;
        var motivo = Perguntar("Desativar acesso",
            $"Desativar o acesso de {a.NomeCompleto} ({a.Identificacao})?\nO voucher {a.CodigoFormatado} é apagado no UniFi agora e os dispositivos conectados com ele caem.",
            "Motivo (ex.: desligamento, check-out antecipado):");
        if (motivo is null) return;
        await Acao(async () =>
        {
            await Servico.DesativarAsync(a.Id, motivo);
            AdicionarLog($"Acesso desativado: {a.Identificacao} · {motivo}");
        });
    }

    private async Task Acao(Func<Task> f)
    {
        _btTrocar.Enabled = _btDesativar.Enabled = false;
        UseWaitCursor = true;
        try { await f(); }
        catch (Exception ex) { MessageBox.Show(FindForm(), ex.Message, "Acessos ao Wi-Fi", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { UseWaitCursor = false; Recarregar(); Alterado?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Confirmação com motivo obrigatório (fica no histórico). Null = cancelou.</summary>
    private string? Perguntar(string titulo, string mensagem, string rotulo)
    {
        using var f = new Form
        {
            Text = titulo, Font = Font, Icon = Visual.Robo, ShowIcon = true, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16),
        };
        var motivo = new TextBox { Width = 400 };
        var ok = new Button { Text = "Confirmar", AutoSize = true, DialogResult = DialogResult.OK, Enabled = false };
        var cancelar = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };
        motivo.TextChanged += (_, _) => ok.Enabled = motivo.Text.Trim().Length >= 3;
        var l = new TableLayoutPanel { AutoSize = true, ColumnCount = 1 };
        l.Controls.Add(new Label { Text = mensagem, AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(3, 0, 3, 10) });
        l.Controls.Add(new Label { Text = rotulo, AutoSize = true });
        l.Controls.Add(motivo);
        var b = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        b.Controls.AddRange([cancelar, ok]);
        l.Controls.Add(b);
        f.Controls.Add(l);
        f.AcceptButton = ok; f.CancelButton = cancelar;
        return f.ShowDialog(FindForm()) == DialogResult.OK ? motivo.Text.Trim() : null;
    }

    // ---------------- Auxiliares ----------------

    private static string Norm(string s) => BotThex.Core.Pdf.Text.RemoveAccents(s).ToLowerInvariant().Trim();
    private static Button Botao(string t) => new() { Text = t, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
    private static Label Rotulo(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(8, 7, 2, 3) };
    private static TabPage Aba(string t, Control c) { var p = new TabPage(t) { Padding = new Padding(4) }; p.Controls.Add(c); return p; }
    private static ListView NovaLista() => new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 9.5f),
    };
}
