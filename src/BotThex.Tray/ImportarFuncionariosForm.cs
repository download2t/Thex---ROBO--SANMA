using System.Text;
using BotThex.Core.Acessos;

namespace BotThex.Tray;

/// <summary>
/// Acessos > Importar planilha: lê a planilha de colaboradores (.xlsx/.csv), mostra a prévia (novos, já cadastrados,
/// repetidos), cria os vouchers dos marcados e permite salvar a lista de códigos para entregar. CPF é opcional.
/// </summary>
internal sealed class ImportarFuncionariosForm : Form
{
    private static readonly Color Verde = Color.FromArgb(21, 128, 61);
    private static readonly Color Vermelho = Color.FromArgb(185, 28, 28);
    private static readonly Color Cinza = Color.FromArgb(100, 116, 139);

    private readonly AcessosServico _servico;
    private readonly ListView _lista = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, CheckBoxes = true, BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Segoe UI", 9.75f),
    };
    private readonly Label _arquivo = new() { AutoSize = true, ForeColor = Cinza, Margin = new Padding(3, 7, 3, 3) };
    private readonly Label _resumo = new() { AutoSize = true, MaximumSize = new Size(900, 0), Margin = new Padding(3, 6, 3, 6) };
    private readonly NumericUpDown _dias;
    private readonly ProgressBar _barra = new() { Width = 260, Height = 18, Visible = false, Margin = new Padding(3, 8, 3, 3) };
    private readonly Button _escolher = new() { Text = "Escolher planilha...", AutoSize = true };
    private readonly Button _modelo = new() { Text = "Salvar modelo...", AutoSize = true };
    private readonly Button _importar = new() { Text = "Importar marcados", AutoSize = true, Enabled = false };
    private readonly Button _salvarLista = new() { Text = "Salvar lista de vouchers...", AutoSize = true, Enabled = false };
    private readonly Button _imprimir = new() { Text = "Imprimir vouchers...", AutoSize = true, Enabled = false };
    private readonly Button _fechar = new() { Text = "Fechar", AutoSize = true, DialogResult = DialogResult.OK };
    private readonly List<(LinhaImportacao Linha, Acesso? Criado, string? Erro)> _resultado = new();

    public int Importados { get; private set; }

    public ImportarFuncionariosForm(AcessosServico servico, int validadePadrao, bool escolherAoAbrir = true, BotThex.Core.Config.BotConfig? cfg = null)
    {
        _servico = servico;
        Text = "Importar funcionários da planilha";
        Font = new Font("Segoe UI", 9.75f);
        Icon = Visual.Robo;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1000, 640);
        MinimumSize = new Size(760, 420);
        Padding = new Padding(16, 12, 16, 12);
        _dias = new NumericUpDown { Minimum = 1, Maximum = 690, Value = Math.Clamp(validadePadrao, 1, 690), Width = 70 };

        foreach (var (t, w) in new[] { ("Linha", 55), ("Nome", 230), ("Setor", 130), ("Função", 150), ("Matrícula", 80), ("CPF", 110), ("Situação / voucher", 220) })
            _lista.Columns.Add(t, w);

        var topo = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        topo.Controls.AddRange([_escolher, _arquivo]);
        var info = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(940, 0), ForeColor = Cinza, Padding = new Padding(3, 4, 3, 0),
            Text = "Colunas reconhecidas pelo nome do cabeçalho, em qualquer ordem: Nome (obrigatória), Setor, Função, CPF/Documento, Matrícula e Id. " +
                   "CPF é opcional. Outras colunas (e-mail, admissão...) são ignoradas e não ficam guardadas. " +
                   "Quem já tem acesso (mesmo Id, matrícula, CPF — ou nome + setor) não ganha outro voucher.",
        };
        var rodape = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 8, 0, 0) };
        rodape.Controls.AddRange([new Label { Text = "Válido por", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, _dias,
            new Label { Text = "dias", AutoSize = true, Margin = new Padding(3, 7, 12, 3) }, _importar, _barra, _imprimir, _salvarLista, _modelo, _fechar]);

        Controls.Add(_lista);
        Controls.Add(_resumo);
        Controls.Add(info);
        Controls.Add(topo);
        Controls.Add(rodape);
        _resumo.Dock = DockStyle.Top;

        _escolher.Click += (_, _) => Escolher();
        _modelo.Click += (_, _) => SalvarModelo();
        _importar.Click += async (_, _) => await ImportarAsync();
        _salvarLista.Click += (_, _) => SalvarLista();
        _imprimir.Visible = cfg is not null;
        _imprimir.Click += (_, _) =>
        {
            var criados = _resultado.Where(r => r.Criado is not null).Select(r => r.Criado!).ToList();
            if (criados.Count == 0 || cfg is null) return;
            using var f = new ImprimirVouchersForm(cfg, _servico, criados, $"{criados.Count} importado(s)");
            f.ShowDialog(this);
        };
        _lista.ItemChecked += (_, _) => AtualizarBotao();
        CancelButton = _fechar;
        if (escolherAoAbrir) Shown += (_, _) => Escolher();
    }

    private void Escolher()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Planilha de funcionários", Filter = "Planilhas (*.xlsx;*.csv)|*.xlsx;*.xlsm;*.csv|Todos os arquivos|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Carregar(dlg.FileName);
    }

    public void Carregar(string arquivo)
    {
        _arquivo.Text = Path.GetFileName(arquivo);
        _lista.Items.Clear();
        _resultado.Clear();
        _salvarLista.Enabled = false;
        PreviaImportacao p;
        try { p = PlanilhaFuncionarios.Prever(arquivo, _servico); }
        catch (Exception ex)
        {
            _resumo.Text = "Não consegui ler a planilha: " + ex.Message + (ex is IOException ? " (feche-a no Excel e tente de novo)" : "");
            _resumo.ForeColor = Vermelho;
            AtualizarBotao();
            return;
        }

        _lista.BeginUpdate();
        foreach (var l in p.Linhas)
        {
            var it = new ListViewItem(new[]
            {
                l.Linha.ToString(), l.Dados.Nome, l.Dados.Setor, l.Dados.Funcao ?? "", l.Dados.Matricula ?? "",
                l.Dados.Documento is null ? "—" : Acesso.Mascarar(l.Dados.Documento), l.Observacao,
            })
            {
                Tag = l, Checked = l.Situacao == SituacaoImportacao.Novo,
                ForeColor = l.Situacao switch { SituacaoImportacao.Novo => SystemColors.WindowText, SituacaoImportacao.JaCadastrado => Verde, _ => Cinza },
            };
            _lista.Items.Add(it);
        }
        _lista.EndUpdate();

        var faltam = new[] { "Setor" }.Where(c => !p.Colunas.ContainsKey(c)).ToList();
        int Qtd(SituacaoImportacao s) => p.Linhas.Count(l => l.Situacao == s);
        _resumo.ForeColor = SystemColors.WindowText;
        _resumo.Text = $"Colunas: {string.Join(", ", p.Colunas.Keys)}" + (faltam.Count > 0 ? $" (sem {string.Join(", ", faltam)}: entra como \"Sem setor\")" : "") + "\n" +
                       $"{Qtd(SituacaoImportacao.Novo)} novo(s) · {Qtd(SituacaoImportacao.JaCadastrado)} já com acesso · " +
                       $"{Qtd(SituacaoImportacao.Repetido)} repetido(s) · {Qtd(SituacaoImportacao.Invalido)} sem nome · " +
                       $"{p.Linhas.Count(l => l.Dados.Documento is null)} sem CPF" +
                       (p.ForaDaPlanilha.Count > 0
                           ? $"\nAtenção: {p.ForaDaPlanilha.Count} funcionário(s) importados antes têm acesso ativo e não estão nesta planilha " +
                             $"({string.Join(", ", p.ForaDaPlanilha.Take(5).Select(f => f.Identificacao))}{(p.ForaDaPlanilha.Count > 5 ? "…" : "")}). Se saíram da empresa, desative pelo painel."
                           : "");
        AtualizarBotao();
    }

    private void AtualizarBotao()
    {
        var n = _lista.CheckedItems.Cast<ListViewItem>().Count(i => i.Tag is LinhaImportacao { Situacao: SituacaoImportacao.Novo } && !Feito(i));
        _importar.Text = n == 0 ? "Importar marcados" : $"Importar {n} marcado(s)";
        _importar.Enabled = n > 0 && UnifiCredencial.Configurado;
    }

    private bool Feito(ListViewItem i) => _resultado.Any(r => ReferenceEquals(r.Linha, i.Tag));

    private async Task ImportarAsync()
    {
        var itens = _lista.CheckedItems.Cast<ListViewItem>().Where(i => i.Tag is LinhaImportacao { Situacao: SituacaoImportacao.Novo } && !Feito(i)).ToList();
        if (itens.Count == 0) return;
        if (MessageBox.Show(this, $"Criar {itens.Count} voucher(s) no UniFi, válidos por {_dias.Value} dias?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        _importar.Enabled = _escolher.Enabled = _fechar.Enabled = _dias.Enabled = false;
        _barra.Visible = true; _barra.Maximum = itens.Count; _barra.Value = 0;
        int ok = 0, erros = 0;
        foreach (var it in itens)
        {
            var l = (LinhaImportacao)it.Tag!;
            try
            {
                var a = await _servico.CadastrarFuncionarioAsync(l.Dados, (int)_dias.Value, "Funcionário importado da planilha");
                _resultado.Add((l, a, null));
                it.SubItems[6].Text = $"Criado · {a.Identificacao} · {a.CodigoFormatado}";
                it.ForeColor = Verde;
                ok++;
            }
            catch (Exception ex)
            {
                _resultado.Add((l, null, ex.Message));
                it.SubItems[6].Text = "Erro: " + ex.Message;
                it.ForeColor = Vermelho;
                erros++;
            }
            _barra.Value++;
            it.EnsureVisible();
        }
        Importados += ok;
        _barra.Visible = false;
        _escolher.Enabled = _fechar.Enabled = _dias.Enabled = true;
        _salvarLista.Enabled = _imprimir.Enabled = _resultado.Any(r => r.Criado is not null);
        AtualizarBotao();
        _resumo.ForeColor = erros == 0 ? Verde : Vermelho;
        _resumo.Text = $"{ok} voucher(s) criado(s)" + (erros > 0 ? $" · {erros} erro(s) — veja a coluna Situação" : "") +
                       ". Use \"Imprimir vouchers\" ou \"Salvar lista de vouchers\" para entregar os códigos.";
    }

    /// <summary>CSV com nome, setor e código de cada voucher criado (para imprimir/entregar).</summary>
    private void SalvarLista()
    {
        using var dlg = new SaveFileDialog
        {
            Title = "Salvar lista de vouchers", Filter = "Planilha CSV (*.csv)|*.csv", FileName = $"vouchers-funcionarios-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var sb = new StringBuilder("Nome;Setor;Função;Matrícula;Identificação;Voucher;Válido até\r\n");
        static string C(string? s) => s is null ? "" : s.Contains(';') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        foreach (var (l, a, _) in _resultado.Where(r => r.Criado is not null))
            sb.Append(string.Join(";", C(a!.NomeCompleto), C(a.Setor), C(a.Funcao), C(a.Matricula), a.Identificacao, a.CodigoFormatado, $"{a.RemoverEm:dd/MM/yyyy}")).Append("\r\n");
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        _servico.Db.Evento("Lista de vouchers exportada", null, $"{_resultado.Count(r => r.Criado is not null)} funcionário(s) → {Path.GetFileName(dlg.FileName)}");
        MessageBox.Show(this, $"Lista salva em:\n{dlg.FileName}\n\nO arquivo tem nomes e códigos de acesso: guarde em local restrito e apague depois de entregar.",
            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void SalvarModelo()
    {
        using var dlg = new SaveFileDialog { Title = "Modelo de planilha", Filter = "Planilha CSV (*.csv)|*.csv", FileName = "modelo-funcionarios.csv" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        PlanilhaFuncionarios.SalvarModelo(dlg.FileName);
        MessageBox.Show(this, "Modelo salvo. Abra no Excel, preencha uma pessoa por linha e salve como .xlsx ou .csv.\nSó a coluna Nome é obrigatória; CPF pode ficar em branco.",
            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
