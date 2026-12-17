using System.Drawing.Drawing2D;
using System.Text;
using BotThex.Core.Acessos;
using BotThex.Core.Config;

namespace BotThex.Tray;

/// <summary>
/// Menu lateral > Histórico: entradas e saídas de vouchers no período — indicadores (quantos entraram,
/// saíram, foram inativados...), gráfico por dia e a lista de movimentos, para acompanhar se o robô está funcionando.
/// </summary>
internal sealed class HistoricoPanel : UserControl
{
    internal static readonly Color Verde = Color.FromArgb(22, 163, 74);
    internal static readonly Color Vermelho = Color.FromArgb(220, 38, 38);
    internal static readonly Color Laranja = Color.FromArgb(234, 88, 12);
    internal static readonly Color Azul = Color.FromArgb(37, 99, 235);
    internal static readonly Color Roxo = Color.FromArgb(124, 58, 237);
    internal static readonly Color Cinza = Color.FromArgb(100, 116, 139);
    internal static readonly Color Ambar = Color.FromArgb(202, 138, 4);

    private readonly BotConfig _cfg;
    private AcessosDb? _db;
    private readonly ComboBox _periodo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly DateTimePicker _de = new() { Format = DateTimePickerFormat.Short, Width = 110 };
    private readonly DateTimePicker _ate = new() { Format = DateTimePickerFormat.Short, Width = 110 };
    private readonly ComboBox _pessoas = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly TextBox _busca = new() { Width = 220, PlaceholderText = "Nome, reserva, UH, setor ou usuário" };
    private readonly Label _resumo = new() { AutoSize = true, ForeColor = Cinza, Margin = new Padding(0, 0, 0, 6) };
    // Indicadores numa linha só, dividindo a largura (encolhem junto com a janela)
    private readonly TableLayoutPanel _cartoes = new() { Dock = DockStyle.Top, Height = 92, ColumnCount = 8, RowCount = 1, Padding = new Padding(0, 4, 0, 6) };
    private readonly GraficoDiario _grafico = new() { Dock = DockStyle.Top, Height = 160, Margin = new Padding(0) };
    private readonly Label _filtroAtivo = new() { AutoSize = true, ForeColor = Azul, Margin = new Padding(0, 6, 0, 4), Cursor = Cursors.Hand };
    private readonly ListView _lista = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 9.75f),
    };
    private readonly Dictionary<Movimento, CartaoIndicador> _porMovimento = new();
    private readonly ToolTip _dicas = new();
    private readonly CheckBox _mostrarSync = new() { Text = "Mostrar sincronizações", AutoSize = true, Margin = new Padding(6, 8, 12, 4) };

    private static string Explicacao(Movimento m) => m switch
    {
        Movimento.Entrada => "Vouchers criados: hóspedes novos da sincronização e funcionários cadastrados ou importados.",
        Movimento.Saida => "Vouchers apagados pelo robô no dia seguinte à partida (ou validade vencida do funcionário).",
        Movimento.Inativacao => "Acessos desativados à mão no painel, com motivo.",
        Movimento.SaidaAntecipada => "Hóspedes que sumiram do relatório antes da partida prevista (o voucher sai no dia seguinte).",
        Movimento.Troca => "Códigos trocados (prorrogação da estadia, código vazado, pedido do hóspede).",
        Movimento.Impressao => "Vouchers impressos para entregar.",
        Movimento.Erro => "Falhas: sincronização que não rodou ou voucher que o UniFi não criou/apagou.",
        _ => "",
    };
    private CartaoIndicador? _cartaoAtivos;
    private List<EventoAcesso> _eventos = new();
    private Movimento? _filtroMovimento;
    private bool _carregando;

    public HistoricoPanel(BotConfig cfg)
    {
        _cfg = cfg;
        Dock = DockStyle.Fill;
        BackColor = Color.White;

        _periodo.Items.AddRange(["Hoje", "Ontem", "Últimos 7 dias", "Últimos 30 dias", "Este mês", "Mês passado", "Personalizado"]);
        _periodo.SelectedIndex = 2;
        _pessoas.Items.AddRange(["Todos", "Hóspedes", "Funcionários"]);
        _pessoas.SelectedIndex = 0;
        foreach (var (t, w) in new[] { ("Quando", 110), ("Movimento", 130), ("Pessoa", 190), ("Tipo", 85), ("Reserva / setor", 150), ("UH", 50), ("Por", 120), ("Detalhe", 420) })
            _lista.Columns.Add(t, w);

        var titulo = new Label { Text = "Histórico de vouchers", AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 2) };
        var textos = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Top };
        textos.Controls.AddRange([titulo, _resumo]);

        static FlowLayoutPanel Par(string rotulo, Control campo)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 10, 0) };
            p.Controls.Add(new Label { Text = rotulo, AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            p.Controls.Add(campo);
            return p;
        }
        var filtros = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 2, 0, 4) };
        filtros.Controls.AddRange([Par("Período:", _periodo), Par("De:", _de), Par("até:", _ate), Par("Pessoas:", _pessoas)]);
        for (var i = 0; i < 8; i++) _cartoes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12.5f));

        foreach (var (m, titulo2, cor) in new[]
                 {
                     (Movimento.Entrada, "Entradas", Verde), (Movimento.Saida, "Check-outs", Azul),
                     (Movimento.Inativacao, "Inativados", Laranja), (Movimento.SaidaAntecipada, "Antecipadas", Ambar),
                     (Movimento.Troca, "Trocas", Roxo), (Movimento.Impressao, "Impressos", Cinza), (Movimento.Erro, "Erros", Vermelho),
                 })
        {
            var c = new CartaoIndicador(titulo2, cor) { Tag = m, Dock = DockStyle.Fill };
            c.Click += (_, _) => FiltrarPor(m);
            _dicas.SetToolTip(c, Explicacao(m) + "\nClique para ver só estes movimentos na lista.");
            _porMovimento[m] = c;
            _cartoes.Controls.Add(c);
        }
        _cartaoAtivos = new CartaoIndicador("Ativos agora", Color.FromArgb(15, 23, 42)) { Cursor = Cursors.Default, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 0) };
        _dicas.SetToolTip(_cartaoAtivos, "Vouchers válidos neste momento (não depende do período).");
        _cartoes.Controls.Add(_cartaoAtivos);

        _filtroAtivo.Click += (_, _) => FiltrarPor(null);
        var tituloLista = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        tituloLista.Controls.Add(new Label { Text = "Movimentos", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Margin = new Padding(0, 6, 10, 4) });
        tituloLista.Controls.Add(new Label { Text = "Buscar:", AutoSize = true, Margin = new Padding(6, 9, 3, 3) });
        tituloLista.Controls.Add(_busca);
        _busca.Margin = new Padding(0, 5, 12, 4);
        tituloLista.Controls.Add(_mostrarSync);
        _mostrarSync.CheckedChanged += (_, _) => Mostrar();
        tituloLista.Controls.Add(_filtroAtivo);
        _filtroAtivo.Margin = new Padding(0, 9, 0, 4);

        var raiz = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12) };
        raiz.Controls.Add(_lista);
        raiz.Controls.Add(tituloLista);
        raiz.Controls.Add(_grafico);
        raiz.Controls.Add(_cartoes);
        raiz.Controls.Add(filtros);
        raiz.Controls.Add(textos);
        Controls.Add(raiz);

        _periodo.SelectedIndexChanged += (_, _) => { AjustarDatas(); Recarregar(); };
        _de.ValueChanged += (_, _) => { if (!_carregando) { _periodo.SelectedIndex = 6; Recarregar(); } };
        _ate.ValueChanged += (_, _) => { if (!_carregando) { _periodo.SelectedIndex = 6; Recarregar(); } };
        _pessoas.SelectedIndexChanged += (_, _) => Mostrar();
        var atraso = new System.Windows.Forms.Timer { Interval = 300 };
        atraso.Tick += (_, _) => { atraso.Stop(); Mostrar(); };
        _busca.TextChanged += (_, _) => { atraso.Stop(); atraso.Start(); };
        AjustarDatas();
    }

    private AcessosDb Db => _db ??= new AcessosDb(_cfg.Acessos.Pasta(_cfg));

    private void AjustarDatas()
    {
        var hoje = DateTime.Today;
        (DateTime de, DateTime ate)? p = _periodo.SelectedIndex switch
        {
            0 => (hoje, hoje),
            1 => (hoje.AddDays(-1), hoje.AddDays(-1)),
            2 => (hoje.AddDays(-6), hoje),
            3 => (hoje.AddDays(-29), hoje),
            4 => (new DateTime(hoje.Year, hoje.Month, 1), hoje),
            5 => (new DateTime(hoje.Year, hoje.Month, 1).AddMonths(-1), new DateTime(hoje.Year, hoje.Month, 1).AddDays(-1)),
            _ => null,
        };
        if (p is null) return;
        _carregando = true;
        _de.Value = p.Value.de; _ate.Value = p.Value.ate;
        _carregando = false;
    }

    /// <summary>Relê o período do registro local.</summary>
    public void Recarregar()
    {
        var de = _de.Value.Date;
        var ate = _ate.Value.Date;
        if (ate < de) (de, ate) = (ate, de);
        try { _eventos = Db.EventosPeriodo(de, ate.AddDays(1)); }
        catch (Exception ex) { _eventos = new(); _resumo.Text = "Não consegui ler o histórico: " + ex.Message; }
        Mostrar();
    }

    private bool PassaPessoas(EventoAcesso e) => _pessoas.SelectedIndex switch
    {
        1 => e.Tipo == TipoAcesso.Hospede,
        2 => e.Tipo == TipoAcesso.Funcionario,
        _ => true,
    };

    private void Mostrar()
    {
        var de = _de.Value.Date;
        var ate = _ate.Value.Date;
        if (ate < de) (de, ate) = (ate, de);
        var doPeriodo = _eventos.Where(e => PassaPessoas(e) || e.Tipo is null).ToList();

        // Indicadores
        foreach (var (m, c) in _porMovimento)
        {
            var l = doPeriodo.Where(e => e.Movimento == m && (m is Movimento.Erro || PassaPessoas(e))).ToList();
            var hosp = l.Count(e => e.Tipo == TipoAcesso.Hospede);
            var func = l.Count(e => e.Tipo == TipoAcesso.Funcionario);
            c.Valor = l.Count.ToString("N0");
            c.Detalhe = m == Movimento.Erro
                ? (l.Count == 0 ? "nenhum problema" : $"{l.Max(e => e.Quando):dd/MM HH:mm}")
                : hosp + func == 0 ? "—" : $"{hosp} hósp · {func} func";
            c.Selecionado = _filtroMovimento == m;
        }
        try
        {
            var ativos = Db.Ativos();
            _cartaoAtivos!.Valor = ativos.Count(a => PassaPessoasTipo(a.Tipo)).ToString("N0");
            _cartaoAtivos.Detalhe = $"{ativos.Count(a => a.Tipo == TipoAcesso.Hospede)} hósp · {ativos.Count(a => a.Tipo == TipoAcesso.Funcionario)} func";
        }
        catch { _cartaoAtivos!.Valor = "?"; }

        // Sincronizações do período
        var syncs = _eventos.Where(e => e.Acao == Movimentos.Sincronizacao).ToList();
        var falhas = _eventos.Count(e => e.Acao == Movimentos.SincronizacaoFalhou);
        var ultima = _eventos.Where(e => e.Acao is Movimentos.Sincronizacao or Movimentos.SincronizacaoFalhou).Select(e => (DateTime?)e.Quando).FirstOrDefault();
        _resumo.Text = $"{de:dd/MM/yyyy} a {ate:dd/MM/yyyy} · {syncs.Count} sincronização(ões) com sucesso" +
                       (falhas > 0 ? $" · {falhas} falha(s)" : "") +
                       (ultima is null ? " · nenhuma sincronização no período" : $" · última em {ultima:dd/MM HH:mm}");
        _resumo.ForeColor = falhas > 0 ? Vermelho : Cinza;

        // Gráfico: entradas × saídas (automáticas + inativadas) por dia ou por mês
        var porMes = (ate - de).TotalDays > 62;
        var baldes = new List<(string Rotulo, int Entradas, int Saidas)>();
        for (var d = porMes ? new DateTime(de.Year, de.Month, 1) : de; d <= ate; d = porMes ? d.AddMonths(1) : d.AddDays(1))
        {
            var fim = porMes ? d.AddMonths(1) : d.AddDays(1);
            var nele = doPeriodo.Where(e => e.Quando >= d && e.Quando < fim && PassaPessoas(e)).ToList();
            baldes.Add((porMes ? d.ToString("MM/yy") : d.ToString("dd/MM"),
                nele.Count(e => e.Movimento == Movimento.Entrada),
                nele.Count(e => e.Movimento is Movimento.Saida or Movimento.Inativacao)));
        }
        _grafico.Definir(baldes, porMes ? "por mês" : "por dia");

        // Lista
        var termo = Norm(_busca.Text);
        var lista = doPeriodo.Where(e =>
                (_filtroMovimento is null ? (_mostrarSync.Checked || e.Movimento != Movimento.Sincronizacao) : e.Movimento == _filtroMovimento) &&
                (_pessoas.SelectedIndex == 0 || PassaPessoas(e)) &&
                (termo.Length == 0 || Norm($"{e.Nome} {e.Identificacao} {e.Reserva} {e.Uh} {e.Setor} {e.Usuario} {e.Detalhe}").Contains(termo)))
            .ToList();
        _filtroAtivo.Text = _filtroMovimento is null ? "" : $"Mostrando só: {Movimentos.Nome(_filtroMovimento.Value)}  ✕ (clique para ver todos)";
        _lista.BeginUpdate();
        _lista.Items.Clear();
        foreach (var e in lista.Take(5000))
        {
            var (cor, negrito) = e.Movimento switch
            {
                Movimento.Entrada => (Verde, false),
                Movimento.Saida => (Azul, false),
                Movimento.Inativacao => (Laranja, false),
                Movimento.SaidaAntecipada => (Ambar, false),
                Movimento.Troca => (Roxo, false),
                Movimento.Erro => (Vermelho, true),
                _ => (Cinza, false),
            };
            var it = new ListViewItem(new[]
            {
                e.Quando.ToString("dd/MM/yy HH:mm"), Movimentos.Nome(e.Movimento), e.Nome.Length > 0 ? e.Nome : "—",
                e.Tipo switch { TipoAcesso.Hospede => "Hóspede", TipoAcesso.Funcionario => "Funcionário", _ => "" },
                e.Tipo == TipoAcesso.Funcionario ? e.Setor ?? "" : e.Reserva ?? "", e.Uh ?? "", e.Usuario, e.Detalhe,
            }) { ForeColor = cor, Tag = e };
            if (negrito) it.Font = new Font(_lista.Font, FontStyle.Bold);
            _lista.Items.Add(it);
        }
        _lista.EndUpdate();
    }

    private bool PassaPessoasTipo(TipoAcesso t) => _pessoas.SelectedIndex switch { 1 => t == TipoAcesso.Hospede, 2 => t == TipoAcesso.Funcionario, _ => true };

    private void FiltrarPor(Movimento? m)
    {
        _filtroMovimento = _filtroMovimento == m ? null : m;
        Mostrar();
    }

    /// <summary>CSV do que está na lista (com os filtros aplicados).</summary>
    public void ExportarCsv()
    {
        using var dlg = new SaveFileDialog
        {
            Title = "Exportar histórico", Filter = "Planilha CSV (*.csv)|*.csv",
            FileName = $"historico-vouchers-{_de.Value:yyyyMMdd}-{_ate.Value:yyyyMMdd}.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        static string C(string? s) => s is null ? "" : s.Contains(';') || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var sb = new StringBuilder("Quando;Movimento;Pessoa;Tipo;Reserva / setor;UH;Por;Detalhe\r\n");
        foreach (ListViewItem it in _lista.Items)
            sb.Append(string.Join(";", it.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => C(s.Text)))).Append("\r\n");
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        MessageBox.Show(FindForm(), $"{_lista.Items.Count} movimento(s) exportado(s) para:\n{dlg.FileName}\n\nO arquivo tem nomes de hóspedes e funcionários: guarde em local restrito.",
            "Exportar histórico", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static string Norm(string s) => BotThex.Core.Pdf.Text.RemoveAccents(s ?? "").ToLowerInvariant().Trim();
}

/// <summary>Cartão de indicador: número grande, título e detalhe; clicável para filtrar a lista.</summary>
internal sealed class CartaoIndicador : Control
{
    private readonly string _titulo;
    private readonly Color _cor;
    private string _valor = "0", _detalhe = "";
    private bool _selecionado;

    public CartaoIndicador(string titulo, Color cor)
    {
        _titulo = titulo;
        _cor = cor;
        Size = new Size(130, 80);
        Margin = new Padding(0, 0, 8, 0);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public string Valor { get => _valor; set { _valor = value; Invalidate(); } }
    public string Detalhe { get => _detalhe; set { _detalhe = value; Invalidate(); } }
    public bool Selecionado { get => _selecionado; set { _selecionado = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(Parent?.BackColor ?? Color.White);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var caminho = Arredondado(r, 8);
        using (var fundo = new SolidBrush(_selecionado ? Color.FromArgb(20, _cor) : Color.FromArgb(248, 250, 252))) g.FillPath(fundo, caminho);
        using (var borda = new Pen(_selecionado ? _cor : Color.FromArgb(226, 232, 240), _selecionado ? 2f : 1f)) g.DrawPath(borda, caminho);
        using (var faixa = new SolidBrush(_cor)) g.FillRectangle(faixa, 0, 10, 4, Height - 20);

        using var fTitulo = new Font("Segoe UI", 8.75f);
        using var fValor = new Font("Segoe UI", 19f, FontStyle.Bold);
        using var fDetalhe = new Font("Segoe UI", 8f);
        using var bTitulo = new SolidBrush(Color.FromArgb(71, 85, 105));
        using var bValor = new SolidBrush(_cor);
        using var bDetalhe = new SolidBrush(Color.FromArgb(100, 116, 139));
        var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(_titulo, fTitulo, bTitulo, new RectangleF(14, 8, Width - 20, 18), fmt);
        g.DrawString(_valor, fValor, bValor, new RectangleF(12, 24, Width - 18, 36), fmt);
        g.DrawString(_detalhe, fDetalhe, bDetalhe, new RectangleF(14, Height - 22, Width - 20, 16), fmt);
    }

    internal static GraphicsPath Arredondado(RectangleF r, float raio)
    {
        var p = new GraphicsPath();
        var d = raio * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>Barras lado a lado: entradas (verde) × saídas e inativações (azul) por dia ou mês.</summary>
internal sealed class GraficoDiario : Control
{
    private List<(string Rotulo, int Entradas, int Saidas)> _dados = new();
    private string _escala = "por dia";

    public GraficoDiario()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public void Definir(List<(string, int, int)> dados, string escala)
    {
        _dados = dados;
        _escala = escala;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(Color.White);
        using var fTitulo = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        using var fPequena = new Font("Segoe UI", 8f);
        using var bTexto = new SolidBrush(Color.FromArgb(15, 23, 42));
        using var bSuave = new SolidBrush(Color.FromArgb(100, 116, 139));
        using var bEntrada = new SolidBrush(HistoricoPanel.Verde);
        using var bSaida = new SolidBrush(HistoricoPanel.Azul);
        g.DrawString($"Entradas e saídas {_escala}", fTitulo, bTexto, 0, 2);

        // Legenda
        var x = Width - 250f;
        g.FillRectangle(bEntrada, x, 9, 10, 10); g.DrawString("Entradas", fPequena, bSuave, x + 14, 6);
        g.FillRectangle(bSaida, x + 85, 9, 10, 10); g.DrawString("Saídas + inativados", fPequena, bSuave, x + 99, 6);

        var area = new RectangleF(34, 30, Width - 44, Height - 56);
        if (_dados.Count == 0 || area.Width < 50 || area.Height < 30) return;
        var max = Math.Max(1, _dados.Max(d => Math.Max(d.Entradas, d.Saidas)));
        var passo = max <= 5 ? 1 : (int)Math.Ceiling(max / 4.0);
        var topo = (int)Math.Ceiling(max / (double)passo) * passo;

        using var grade = new Pen(Color.FromArgb(226, 232, 240));
        for (var v = 0; v <= topo; v += passo)
        {
            var y = area.Bottom - v * area.Height / topo;
            g.DrawLine(grade, area.Left, y, area.Right, y);
            var t = v.ToString();
            g.DrawString(t, fPequena, bSuave, area.Left - 6 - g.MeasureString(t, fPequena).Width, y - 7);
        }

        var largura = area.Width / _dados.Count;
        var barra = Math.Max(1.5f, Math.Min(18f, largura * 0.36f));
        var cadaRotulo = Math.Max(1, (int)Math.Ceiling(42 / largura));
        for (var i = 0; i < _dados.Count; i++)
        {
            var (rot, ent, sai) = _dados[i];
            var cx = area.Left + largura * i + largura / 2;
            void Barra(Brush b, int v, float dx)
            {
                if (v == 0) return;
                var h = v * area.Height / topo;
                g.FillRectangle(b, cx + dx, area.Bottom - h, barra, h);
            }
            Barra(bEntrada, ent, -barra - 1);
            Barra(bSaida, sai, 1);
            if (i % cadaRotulo == 0)
            {
                var w = g.MeasureString(rot, fPequena).Width;
                g.DrawString(rot, fPequena, bSuave, cx - w / 2, area.Bottom + 4);
            }
        }
    }
}
