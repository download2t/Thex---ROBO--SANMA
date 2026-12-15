using BotThex.Core.Acessos;

namespace BotThex.Tray;

/// <summary>Cadastro manual de funcionário: nome, documento e setor → voucher pessoal do Wi-Fi.</summary>
internal sealed class FuncionarioForm : Form
{
    public Acesso? Criado { get; private set; }

    public FuncionarioForm(AcessosServico servico, int validadePadrao, BotThex.Core.Config.BotConfig? cfg = null)
    {
        Text = "Novo acesso de funcionário";
        Font = new Font("Segoe UI", 9.75f);
        Icon = Visual.Robo;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var nome = new TextBox { Width = 360, PlaceholderText = "Nome e sobrenome" };
        var documento = new TextBox { Width = 200, PlaceholderText = "Opcional" };
        var matricula = new TextBox { Width = 120, PlaceholderText = "Opcional" };
        var funcao = new TextBox { Width = 200, PlaceholderText = "Opcional" };
        var setor = new ComboBox { Width = 200, DropDownStyle = ComboBoxStyle.DropDown };
        setor.Items.AddRange(servico.Db.Listar("tipo = $t", ("$t", TipoAcesso.Funcionario.ToString()))
            .Select(f => f.Setor ?? "").Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToArray<object>());
        var dias = new NumericUpDown { Minimum = 1, Maximum = 690, Value = Math.Clamp(validadePadrao, 1, 690), Width = 70 };
        var resultado = new Label { AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(3, 8, 3, 3) };
        var codigo = new TextBox
        {
            ReadOnly = true, Visible = false, Width = 360, BorderStyle = BorderStyle.None, BackColor = Color.White, TextAlign = HorizontalAlignment.Center,
            Font = new Font("Consolas", 22f, FontStyle.Bold), ForeColor = Color.FromArgb(21, 128, 61), Margin = new Padding(3, 8, 3, 3),
        };
        var info = new Label
        {
            AutoSize = true, MaximumSize = new Size(380, 0), ForeColor = Color.FromArgb(100, 116, 139), Margin = new Padding(3, 10, 3, 3),
            Text = "O voucher é pessoal: tudo o que for feito na rede com ele fica registrado em nome deste colaborador. " +
                   "CPF e matrícula são opcionais; o CPF aparece mascarado no painel.",
        };
        var criar = new Button { Text = "Criar voucher", AutoSize = true };
        var copiar = new Button { Text = "Copiar código", AutoSize = true, Visible = false };
        var imprimir = new Button { Text = "Imprimir...", AutoSize = true, Visible = false };
        imprimir.Click += (_, _) =>
        {
            if (Criado is null || cfg is null) return;
            using var f = new ImprimirVouchersForm(cfg, servico, [Criado], Criado.NomeCompleto);
            f.ShowDialog(this);
        };
        var fechar = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };

        void Mostrar(string msg, bool erro)
        {
            resultado.Text = msg;
            resultado.ForeColor = erro ? Color.FromArgb(185, 28, 28) : Color.FromArgb(21, 128, 61);
        }

        criar.Click += async (_, _) =>
        {
            criar.Enabled = false;
            Mostrar("Criando voucher no UniFi…", erro: false);
            try
            {
                Criado = await servico.CadastrarFuncionarioAsync(new AcessosServico.DadosFuncionario(nome.Text, setor.Text, documento.Text, matricula.Text, funcao.Text), (int)dias.Value, "Funcionário cadastrado");
                Mostrar($"Acesso criado: {Criado.Identificacao} · {Criado.Setor} · válido até {Criado.RemoverEm:dd/MM/yyyy}. Entregue o código ao colaborador:", erro: false);
                codigo.Text = Criado.CodigoFormatado;
                codigo.Visible = copiar.Visible = true;
                imprimir.Visible = cfg is not null;
                nome.Enabled = documento.Enabled = matricula.Enabled = funcao.Enabled = setor.Enabled = dias.Enabled = false;
                criar.Visible = false;
                fechar.Text = "Fechar";
                fechar.DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { Mostrar(ex.Message, erro: true); criar.Enabled = true; }
        };
        copiar.Click += (_, _) => Clipboard.SetText(codigo.Text);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = "Nome completo", AutoSize = true });
        layout.Controls.Add(nome);
        layout.Controls.Add(UnifiForm.Linha("Setor:", setor));
        layout.Controls.Add(UnifiForm.Linha("Função:", funcao));
        layout.Controls.Add(UnifiForm.Linha("CPF / documento:", documento));
        layout.Controls.Add(UnifiForm.Linha("Matrícula:", matricula));
        layout.Controls.Add(UnifiForm.Linha("Válido por", dias, "dias"));
        layout.Controls.Add(resultado);
        layout.Controls.Add(codigo);
        layout.Controls.Add(info);
        var botoes = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        botoes.Controls.Add(fechar);
        botoes.Controls.Add(criar);
        botoes.Controls.Add(copiar);
        botoes.Controls.Add(imprimir);
        layout.Controls.Add(botoes);
        Controls.Add(layout);
        AcceptButton = criar;
        CancelButton = fechar;
    }
}
