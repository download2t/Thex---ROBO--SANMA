using BotThex.Core.Config;

namespace BotThex.Tray;

/// <summary>Configurações editáveis pela bandeja (gravadas em appsettings.Local.json).</summary>
internal sealed class ConfiguracoesForm : Form
{
    public ConfiguracoesForm(BotConfig cfg)
    {
        Text = "Configurações do Robô THEx";
        Font = new Font("Segoe UI", 9.75f);
        Icon = Visual.Robo;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var cinza = Color.FromArgb(100, 116, 139);

        // --- Execução automática ---
        var auto = new CheckBox { Text = "Executar automaticamente todo dia", AutoSize = true, Checked = cfg.ModoAutomatico, Font = new Font(Font, FontStyle.Bold) };
        var horario = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 80,
            Value = DateTime.Today.Add(cfg.Horario.ToTimeSpan()),
        };
        var dias = new NumericUpDown { Minimum = 0, Maximum = 30, Value = Math.Clamp(cfg.DiasAtras, 0, 30), Width = 56 };
        var exemplo = new Label { AutoSize = true, ForeColor = cinza, Margin = new Padding(3, 2, 3, 8) };
        void AtualizarExemplo()
        {
            var d = DateTime.Today.AddDays(-(int)dias.Value);
            exemplo.Text = auto.Checked
                ? $"Ex.: hoje às {horario.Value:HH:mm} baixa os dados de {d:dd/MM/yyyy}" + (dias.Value == 1 ? " (ontem)." : dias.Value == 0 ? " (hoje)." : ".")
                : "Automático desligado: o robô só roda quando você mandar (menu Executar / enviar manualmente).";
            horario.Enabled = dias.Enabled = auto.Checked;
        }
        auto.CheckedChanged += (_, _) => AtualizarExemplo();
        horario.ValueChanged += (_, _) => AtualizarExemplo();
        dias.ValueChanged += (_, _) => AtualizarExemplo();
        AtualizarExemplo();

        var linhaHora = Linha(new Label { Text = "Horário:", AutoSize = true, Margin = new Padding(20, 7, 3, 3) }, horario,
                              new Label { Text = "Baixar dados de", AutoSize = true, Margin = new Padding(16, 7, 3, 3) }, dias,
                              new Label { Text = "dia(s) antes", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });

        // --- Envio ---
        var enviar = new CheckBox { Text = "Enviar ao WebSanma logo depois de baixar", AutoSize = true, Checked = cfg.EnviarAoWebSanma, Margin = new Padding(3, 10, 3, 0) };
        var enviarInfo = new Label
        {
            AutoSize = true, ForeColor = cinza, MaximumSize = new Size(460, 0), Margin = new Padding(20, 2, 3, 8),
            Text = "Desmarcado: os dados ficam só no PC e você envia quando quiser (menu Executar / enviar manualmente > Só enviar).",
        };

        var tentativas = new NumericUpDown { Minimum = 1, Maximum = 5, Value = Math.Clamp(cfg.TentativasPorRelatorio, 1, 5), Width = 56 };
        var linhaTent = Linha(new Label { Text = "Tentativas por relatório:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, tentativas);

        // --- Relatórios ---
        var lista = new CheckedListBox { CheckOnClick = true, Width = 460, Height = 254, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
        foreach (var r in cfg.RelatoriosWebSanma.Where(r => BotThex.Core.Reports.ReportParsers.Get(r.Id) is not null)) lista.Items.Add(new Item(r), r.Ativo);
        var todos = new LinkLabel { Text = "Marcar todos", AutoSize = true };
        var nenhum = new LinkLabel { Text = "Desmarcar todos", AutoSize = true };
        todos.LinkClicked += (_, _) => { for (var i = 0; i < lista.Items.Count; i++) lista.SetItemChecked(i, true); };
        nenhum.LinkClicked += (_, _) => { for (var i = 0; i < lista.Items.Count; i++) lista.SetItemChecked(i, false); };

        var salvar = new Button { Text = "Salvar", AutoSize = true };
        var cancelar = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };
        salvar.Click += (_, _) =>
        {
            if (lista.CheckedItems.Count == 0)
            {
                MessageBox.Show("Marque pelo menos um relatório.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            cfg.ModoAutomatico = auto.Checked;
            cfg.HorarioExecucao = horario.Value.ToString("HH:mm");
            cfg.DiasAtras = (int)dias.Value;
            cfg.EnviarAoWebSanma = enviar.Checked;
            cfg.TentativasPorRelatorio = (int)tentativas.Value;
            for (var i = 0; i < lista.Items.Count; i++) ((Item)lista.Items[i]).Rel.Ativo = lista.GetItemChecked(i);
            try { cfg.SalvarPreferencias(); }
            catch (Exception ex) { MessageBox.Show($"Não consegui gravar: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            DialogResult = DialogResult.OK;
        };

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.Add(auto);
        layout.Controls.Add(linhaHora);
        layout.Controls.Add(exemplo);
        layout.Controls.Add(enviar);
        layout.Controls.Add(enviarInfo);
        layout.Controls.Add(linhaTent);
        layout.Controls.Add(new Label { Text = "Relatórios da execução automática e do \"Executar agora\":", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 12, 3, 3) });
        layout.Controls.Add(lista);
        layout.Controls.Add(Linha(todos, nenhum));
        var botoes = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        botoes.Controls.Add(cancelar);
        botoes.Controls.Add(salvar);
        layout.Controls.Add(botoes);
        Controls.Add(layout);
        AcceptButton = salvar;
        CancelButton = cancelar;
    }

    internal static FlowLayoutPanel Linha(params Control[] cs)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        p.Controls.AddRange(cs);
        return p;
    }

    private sealed record Item(ReportDefinition Rel)
    {
        public override string ToString() => Rel.Setores.Count == 0 ? Rel.Nome : $"{Rel.Nome}   ({string.Join(", ", Rel.Setores)})";
    }
}
