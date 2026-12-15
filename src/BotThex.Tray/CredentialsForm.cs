using BotThex.Core.Config;

namespace BotThex.Tray;

/// <summary>Grava usuário/senha do robô no Gerenciador de Credenciais do Windows.</summary>
internal sealed class CredentialsForm : Form
{
    public CredentialsForm()
    {
        Text = "Acesso ao THEx (usuário do robô)";
        Font = new Font("Segoe UI", 9.75f);
        Icon = Visual.Robo;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var atual = CredentialStore.Load();
        var usuario = new TextBox { Width = 300, Text = atual?.Usuario ?? "" };
        var senha = new TextBox { Width = 300, UseSystemPasswordChar = true, PlaceholderText = atual is null ? "" : "(mantida — preencha só para trocar)" };
        var info = new Label
        {
            AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = Color.FromArgb(100, 116, 139),
            Text = "Use o usuário exclusivo do robô, só de consulta. A senha fica criptografada no Windows deste computador, nunca em arquivo.",
        };
        var salvar = new Button { Text = "Salvar", AutoSize = true, DialogResult = DialogResult.None };
        var cancelar = new Button { Text = "Cancelar", AutoSize = true, DialogResult = DialogResult.Cancel };

        salvar.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(usuario.Text)) { MessageBox.Show("Informe o usuário."); return; }
            var novaSenha = senha.Text.Length > 0 ? senha.Text : atual?.Senha;
            if (string.IsNullOrEmpty(novaSenha)) { MessageBox.Show("Informe a senha."); return; }
            CredentialStore.Save(usuario.Text.Trim(), novaSenha);
            DialogResult = DialogResult.OK;
        };

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = "Usuário", AutoSize = true });
        layout.Controls.Add(usuario);
        layout.Controls.Add(new Label { Text = "Senha", AutoSize = true, Margin = new Padding(3, 8, 3, 3) });
        layout.Controls.Add(senha);
        layout.Controls.Add(info);
        var botoes = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        botoes.Controls.Add(cancelar);
        botoes.Controls.Add(salvar);
        layout.Controls.Add(botoes);
        Controls.Add(layout);
        AcceptButton = salvar;
        CancelButton = cancelar;
    }
}
