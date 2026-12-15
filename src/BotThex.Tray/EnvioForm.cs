using BotThex.Core.Envio;

namespace BotThex.Tray;

/// <summary>Endereço da API + chave do robô no WebSanma (Gerenciador de Credenciais do Windows).</summary>
internal sealed class EnvioForm : Form
{
    public EnvioForm()
    {
        Text = "Envio ao WebSanma";
        Font = new Font("Segoe UI", 9.75f);
        Icon = Visual.Robo;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var atual = WebSanmaCredencial.Load();
        var url = new TextBox { Width = 420, Text = atual?.Url ?? "", PlaceholderText = "https://seu-websanma/api/thex/relatorios" };
        var chave = new TextBox
        {
            Width = 420, UseSystemPasswordChar = true,
            PlaceholderText = atual is { Chave.Length: > 0 } ? "(mantida — preencha só para trocar)" : "",
        };
        var resultado = new Label { AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(3, 8, 3, 3) };
        var info = new Label
        {
            AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = Color.FromArgb(100, 116, 139), Margin = new Padding(3, 10, 3, 3),
            Text = "A chave é gerada no WebSanma, exclusiva do robô. Ela fica criptografada no Windows deste computador, nunca em arquivo.\n" +
                   "Sem configuração, o robô só grava os dados no PC; os dias não enviados são reenviados quando o envio for configurado (até 7 dias).",
        };
        var testar = new Button { Text = "Testar conexão", AutoSize = true };
        var salvar = new Button { Text = "Salvar", AutoSize = true };
        var remover = new Button { Text = "Remover", AutoSize = true, Enabled = atual is not null };
        var cancelar = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };

        string? ChaveEfetiva() => chave.Text.Length > 0 ? chave.Text : atual?.Chave;

        bool Validar()
        {
            if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http"))
            { Mostrar("Informe o endereço completo da API (https://…).", erro: true); return false; }
            if (u.Scheme == "http" && !u.IsLoopback)
            { Mostrar("Use https — a chave e os dados de hóspedes não podem trafegar sem criptografia.", erro: true); return false; }
            if (string.IsNullOrEmpty(ChaveEfetiva())) { Mostrar("Informe a chave da API.", erro: true); return false; }
            return true;
        }

        void Mostrar(string msg, bool erro)
        {
            resultado.Text = msg;
            resultado.ForeColor = erro ? Color.FromArgb(185, 28, 28) : Color.FromArgb(21, 128, 61);
        }

        testar.Click += async (_, _) =>
        {
            if (!Validar()) return;
            testar.Enabled = salvar.Enabled = false;
            Mostrar("Testando…", erro: false);
            resultado.ForeColor = SystemColors.GrayText;
            var r = await WebSanmaEnvio.TestarAsync(url.Text.Trim(), ChaveEfetiva()!);
            Mostrar(r.Mensagem, erro: r.Resultado != ResultadoEnvio.Enviado);
            testar.Enabled = salvar.Enabled = true;
        };

        salvar.Click += (_, _) =>
        {
            if (!Validar()) return;
            WebSanmaCredencial.Save(url.Text.Trim(), ChaveEfetiva()!);
            DialogResult = DialogResult.OK;
        };

        remover.Click += (_, _) =>
        {
            if (MessageBox.Show("Remover o endereço e a chave do WebSanma deste computador?\nO robô passa a só gravar os dados no PC.",
                    "Envio ao WebSanma", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            WebSanmaCredencial.Delete();
            DialogResult = DialogResult.OK;
        };

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = "Endereço da API", AutoSize = true });
        layout.Controls.Add(url);
        layout.Controls.Add(new Label { Text = "Chave da API (X-Api-Key)", AutoSize = true, Margin = new Padding(3, 8, 3, 3) });
        layout.Controls.Add(chave);
        layout.Controls.Add(resultado);
        layout.Controls.Add(info);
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
}
