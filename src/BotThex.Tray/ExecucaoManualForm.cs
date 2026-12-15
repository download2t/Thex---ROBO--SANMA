using BotThex.Core.Config;

namespace BotThex.Tray;

internal enum AcaoManual { BaixarEEnviar, SoBaixar, SoEnviar }

/// <summary>Execução manual: escolhe a(s) data(s), os relatórios e se baixa, envia ou os dois.</summary>
internal sealed class ExecucaoManualForm : Form
{
    public AcaoManual Acao { get; private set; }
    public DateOnly De { get; private set; }
    public DateOnly Ate { get; private set; }
    public IReadOnlyList<string> Relatorios { get; private set; } = [];

    public ExecucaoManualForm(BotConfig cfg, bool envioConfigurado)
    {
        Text = "Executar / enviar manualmente";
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

        var padrao = DateTime.Today.AddDays(-cfg.DiasAtras);
        var de = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 120, MaxDate = DateTime.Today, Value = padrao };
        var ate = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 120, MaxDate = DateTime.Today, Value = padrao, Enabled = false };
        var periodo = new CheckBox { Text = "até", AutoSize = true, Margin = new Padding(16, 6, 3, 3) };
        periodo.CheckedChanged += (_, _) => { ate.Enabled = periodo.Checked; if (!periodo.Checked) ate.Value = de.Value; };
        de.ValueChanged += (_, _) => { if (!periodo.Checked || ate.Value < de.Value) ate.Value = de.Value; };
        var info = new Label
        {
            AutoSize = true, ForeColor = cinza, MaximumSize = new Size(460, 0), Margin = new Padding(3, 2, 3, 8),
            Text = "Data de referência = o dia dos dados (ex.: ontem). Com \"até\", roda um dia de cada vez.\n" +
                   "Governança é foto do momento: sai sempre com a situação atual, qualquer que seja a data.",
        };

        var lista = new CheckedListBox { CheckOnClick = true, Width = 460, Height = 254, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
        foreach (var r in cfg.RelatoriosWebSanma.Where(r => BotThex.Core.Reports.ReportParsers.Get(r.Id) is not null)) lista.Items.Add(new Item(r), r.Ativo);
        var todos = new LinkLabel { Text = "Marcar todos", AutoSize = true };
        var nenhum = new LinkLabel { Text = "Desmarcar todos", AutoSize = true };
        todos.LinkClicked += (_, _) => { for (var i = 0; i < lista.Items.Count; i++) lista.SetItemChecked(i, true); };
        nenhum.LinkClicked += (_, _) => { for (var i = 0; i < lista.Items.Count; i++) lista.SetItemChecked(i, false); };

        var btBaixarEnviar = new Button { Text = "Baixar e enviar", AutoSize = true, Enabled = envioConfigurado };
        var btBaixar = new Button { Text = "Só baixar", AutoSize = true };
        var btEnviar = new Button { Text = "Só enviar (já baixados)", AutoSize = true, Enabled = envioConfigurado };
        var cancelar = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };
        var semEnvio = new Label
        {
            AutoSize = true, ForeColor = Color.FromArgb(194, 120, 3), MaximumSize = new Size(460, 0), Visible = !envioConfigurado,
            Text = "Envio ao WebSanma não configurado (menu > Configurar envio ao WebSanma): por enquanto só dá para baixar.",
        };

        void Confirmar(AcaoManual a)
        {
            if (lista.CheckedItems.Count == 0) { MessageBox.Show("Marque pelo menos um relatório.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            De = DateOnly.FromDateTime(de.Value.Date);
            Ate = DateOnly.FromDateTime((periodo.Checked ? ate.Value : de.Value).Date);
            if (Ate.DayNumber - De.DayNumber > 31) { MessageBox.Show("Escolha no máximo 31 dias por vez.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            Relatorios = lista.CheckedItems.Cast<Item>().Select(i => i.Rel.Id).ToList();
            Acao = a;
            DialogResult = DialogResult.OK;
        }
        btBaixarEnviar.Click += (_, _) => Confirmar(AcaoManual.BaixarEEnviar);
        btBaixar.Click += (_, _) => Confirmar(AcaoManual.SoBaixar);
        btEnviar.Click += (_, _) => Confirmar(AcaoManual.SoEnviar);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = "Data de referência", AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
        layout.Controls.Add(ConfiguracoesForm.Linha(de, periodo, ate));
        layout.Controls.Add(info);
        layout.Controls.Add(new Label { Text = "Relatórios", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 6, 3, 3) });
        layout.Controls.Add(lista);
        layout.Controls.Add(ConfiguracoesForm.Linha(todos, nenhum));
        layout.Controls.Add(semEnvio);
        var botoes = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        botoes.Controls.Add(cancelar);
        botoes.Controls.Add(btEnviar);
        botoes.Controls.Add(btBaixar);
        botoes.Controls.Add(btBaixarEnviar);
        layout.Controls.Add(botoes);
        Controls.Add(layout);
        AcceptButton = envioConfigurado ? btBaixarEnviar : btBaixar;
        CancelButton = cancelar;
    }

    private sealed record Item(ReportDefinition Rel)
    {
        public override string ToString() => Rel.Nome;
    }
}
