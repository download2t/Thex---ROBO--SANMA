using BotThex.Core.Acessos;
using BotThex.Core.Config;

namespace BotThex.Tray;

/// <summary>Acessos > Configurar: endereço + API key do UDM (Gerenciador de Credenciais) e regras da sincronização.</summary>
internal sealed class UnifiForm : Form
{
    public UnifiForm(BotConfig cfg)
    {
        var ac = cfg.Acessos;
        Text = "Acessos ao Wi-Fi — configuração";
        Font = new Font("Segoe UI", 9.75f);
        Icon = Visual.Robo;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var atual = UnifiCredencial.Load();
        var url = new TextBox { Width = 420, Text = atual?.Url ?? "", PlaceholderText = "https://192.168.1.1" };
        var chave = new TextBox
        {
            Width = 420, UseSystemPasswordChar = true,
            PlaceholderText = atual is { ApiKey.Length: > 0 } ? "(mantida — preencha só para trocar)" : "",
        };
        var site = new TextBox { Width = 200, Text = ac.SiteUniFi, PlaceholderText = "(vazio = o único site)" };
        var certificado = new CheckBox { Text = "Aceitar o certificado próprio do UDM (rede local)", AutoSize = true, Checked = ac.IgnorarCertificado };
        var resultado = new Label { AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(3, 8, 3, 3) };

        var automatico = new CheckBox { Text = "Sincronizar automaticamente (Hóspedes na Casa → vouchers)", AutoSize = true, Checked = ac.Ativo };
        var intervalo = new NumericUpDown { Minimum = 10, Maximum = 240, Increment = 5, Value = Math.Clamp(ac.IntervaloMinutos, 10, 240), Width = 70 };
        var folga = new NumericUpDown { Minimum = 0, Maximum = 30, Value = Math.Clamp(ac.FolgaVoucherDias, 0, 30), Width = 70 };
        var validadeFunc = new NumericUpDown { Minimum = 1, Maximum = 690, Value = Math.Clamp(ac.ValidadeFuncionarioDias, 1, 690), Width = 70 };
        var historico = new NumericUpDown { Minimum = 30, Maximum = 3650, Increment = 30, Value = Math.Clamp(ac.DiasManterHistorico, 30, 3650), Width = 70 };

        var testar = new Button { Text = "Testar conexão", AutoSize = true };
        var salvar = new Button { Text = "Salvar", AutoSize = true };
        var remover = new Button { Text = "Remover UniFi", AutoSize = true, Enabled = atual is not null };
        var cancelar = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };

        string? ChaveEfetiva() => chave.Text.Length > 0 ? chave.Text : atual?.ApiKey;
        void Mostrar(string msg, bool erro)
        {
            resultado.Text = msg;
            resultado.ForeColor = erro ? Color.FromArgb(185, 28, 28) : Color.FromArgb(21, 128, 61);
        }
        bool Validar()
        {
            if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out var u) || u.Scheme != "https")
            { Mostrar("Informe o endereço do UDM com https:// (ex.: https://192.168.1.1).", erro: true); return false; }
            if (string.IsNullOrEmpty(ChaveEfetiva())) { Mostrar("Informe a API key (UniFi Network > Configurações > Integrações).", erro: true); return false; }
            return true;
        }
        AcessosConfig Copia() => new()
        {
            SiteUniFi = site.Text.Trim(), IgnorarCertificado = certificado.Checked,
        };

        testar.Click += async (_, _) =>
        {
            if (!Validar()) return;
            testar.Enabled = salvar.Enabled = false;
            Mostrar("Testando…", erro: false);
            resultado.ForeColor = SystemColors.GrayText;
            try
            {
                using var u = new UnifiClient(url.Text.Trim(), ChaveEfetiva()!, Copia());
                Mostrar(await u.TestarAsync(), erro: false);
            }
            catch (Exception ex) { Mostrar(ex.InnerException?.Message is { } i ? $"{ex.Message} ({i})" : ex.Message, erro: true); }
            finally { testar.Enabled = salvar.Enabled = true; }
        };

        salvar.Click += (_, _) =>
        {
            if (url.Text.Trim().Length > 0 || chave.Text.Length > 0)
            {
                if (!Validar()) return;
                UnifiCredencial.Save(url.Text.Trim(), ChaveEfetiva()!);
            }
            ac.SiteUniFi = site.Text.Trim();
            ac.IgnorarCertificado = certificado.Checked;
            ac.Ativo = automatico.Checked;
            ac.IntervaloMinutos = (int)intervalo.Value;
            ac.FolgaVoucherDias = (int)folga.Value;
            ac.ValidadeFuncionarioDias = (int)validadeFunc.Value;
            ac.DiasManterHistorico = (int)historico.Value;
            try { cfg.SalvarPreferencias(); }
            catch (Exception ex) { Mostrar($"Não consegui gravar: {ex.Message}", erro: true); return; }
            DialogResult = DialogResult.OK;
        };

        remover.Click += (_, _) =>
        {
            if (MessageBox.Show("Remover o endereço e a API key do UniFi deste computador?\nOs vouchers já criados continuam no UniFi.",
                    "Acessos ao Wi-Fi", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            UnifiCredencial.Delete();
            DialogResult = DialogResult.OK;
        };

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.Add(Titulo("UniFi (UDM Pro)"));
        layout.Controls.Add(new Label { Text = "Endereço do UDM", AutoSize = true });
        layout.Controls.Add(url);
        layout.Controls.Add(new Label { Text = "API key (UniFi Network > Configurações > Integrações)", AutoSize = true, Margin = new Padding(3, 8, 3, 3) });
        layout.Controls.Add(chave);
        layout.Controls.Add(Linha("Site:", site));
        layout.Controls.Add(certificado);
        layout.Controls.Add(resultado);

        layout.Controls.Add(Titulo("Sincronização"));
        layout.Controls.Add(automatico);
        layout.Controls.Add(Linha("Baixar Hóspedes na Casa a cada", intervalo, "minutos"));
        layout.Controls.Add(Linha("Folga na validade do voucher do hóspede:", folga, "dia(s) (o robô apaga no dia seguinte à partida)"));
        layout.Controls.Add(Linha("Validade do voucher de funcionário:", validadeFunc, "dias"));
        layout.Controls.Add(Linha("Guardar histórico (acessos e conexões) por", historico, "dias"));
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = Color.FromArgb(100, 116, 139), Margin = new Padding(3, 10, 3, 3),
            Text = "A API key fica criptografada no Windows deste computador, nunca em arquivo. " +
                   "Os dados dos hóspedes e funcionários ficam só no registro local deste servidor.",
        });

        var botoes = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        botoes.Controls.Add(cancelar);
        botoes.Controls.Add(salvar);
        botoes.Controls.Add(testar);
        botoes.Controls.Add(remover);
        layout.Controls.Add(botoes);
        Controls.Add(layout);
        AcceptButton = salvar;
        CancelButton = cancelar;
    }

    private static Label Titulo(string t) => new() { Text = t, AutoSize = true, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Margin = new Padding(3, 10, 3, 4) };

    internal static FlowLayoutPanel Linha(string rotulo, Control c, string? depois = null)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        p.Controls.Add(new Label { Text = rotulo, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) });
        p.Controls.Add(c);
        if (depois is not null) p.Controls.Add(new Label { Text = depois, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) });
        return p;
    }
}
