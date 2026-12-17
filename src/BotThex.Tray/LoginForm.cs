using System.Drawing.Drawing2D;

namespace BotThex.Tray;

/// <summary>Tela de entrada: marca à esquerda (fundo escuro do menu lateral), usuário e senha à direita.</summary>
internal sealed class LoginForm : Form
{
    private static readonly Color Escuro = Color.FromArgb(15, 23, 42);
    private static readonly Color Azul = Color.FromArgb(37, 99, 235);
    private static readonly Color Dourado = Color.FromArgb(166, 124, 58);

    public LoginForm()
    {
        Text = "Robô THEx — Entrar";
        Icon = Visual.Robo;
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(680, 420);
        BackColor = Color.White;
        ShowInTaskbar = true;
        TopMost = true;

        // Lado da marca
        var marca = new PainelMarca { Dock = DockStyle.Left, Width = 270 };

        // Formulário
        var usuario = new TextBox { Width = 300, Font = new Font("Segoe UI", 11f), PlaceholderText = "Usuário" };
        var senha = new TextBox { Width = 300, Font = new Font("Segoe UI", 11f), UseSystemPasswordChar = true, PlaceholderText = "Senha" };
        var mostrar = new CheckBox { Text = "Mostrar senha", AutoSize = true, ForeColor = Color.FromArgb(100, 116, 139), Margin = new Padding(0, 4, 0, 0) };
        var lembrar = new CheckBox { Text = "Lembrar a senha neste computador", AutoSize = true, ForeColor = Color.FromArgb(100, 116, 139), Margin = new Padding(0, 2, 0, 0) };
        var salvo = Sessao.Salvo();
        if (salvo is { } sv)
        {
            usuario.Text = sv.Login;
            senha.Text = sv.Senha;
            lembrar.Checked = true;
        }
        mostrar.CheckedChanged += (_, _) =>
        {
            // Senha lembrada não aparece em texto: mostrar só vale para o que for digitado agora
            if (mostrar.Checked && salvo is not null && senha.Text == salvo.Value.Senha) { senha.Clear(); salvo = null; }
            senha.UseSystemPasswordChar = !mostrar.Checked;
        };
        var erro = new Label { AutoSize = true, ForeColor = Color.FromArgb(185, 28, 28), MaximumSize = new Size(300, 0), Margin = new Padding(0, 8, 0, 0) };
        var entrar = new Button
        {
            Text = "Entrar", Width = 300, Height = 40, FlatStyle = FlatStyle.Flat, BackColor = Azul, ForeColor = Color.White,
            Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Cursor = Cursors.Hand, Margin = new Padding(0, 14, 0, 0),
        };
        entrar.FlatAppearance.BorderSize = 0;
        entrar.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 78, 216);
        var cancelar = new LinkLabel
        {
            Text = "Cancelar", AutoSize = true, LinkColor = Color.FromArgb(100, 116, 139), ActiveLinkColor = Azul,
            LinkBehavior = LinkBehavior.HoverUnderline, Margin = new Padding(0, 10, 0, 0),
        };
        cancelar.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        Label Rotulo(string t) => new() { Text = t, AutoSize = true, ForeColor = Color.FromArgb(51, 65, 85), Font = new Font("Segoe UI", 9f, FontStyle.Bold), Margin = new Padding(0, 12, 0, 4) };
        var coluna = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(0) };
        coluna.Controls.Add(new Label { Text = "Entrar", AutoSize = true, Font = new Font("Segoe UI", 18f, FontStyle.Bold), ForeColor = Escuro, Margin = new Padding(0) });
        coluna.Controls.Add(new Label
        {
            Text = "Acesso restrito a administradores e gestores.", AutoSize = true, ForeColor = Color.FromArgb(100, 116, 139), Margin = new Padding(0, 2, 0, 6),
        });
        coluna.Controls.Add(Rotulo("Usuário"));
        coluna.Controls.Add(usuario);
        coluna.Controls.Add(Rotulo("Senha"));
        coluna.Controls.Add(senha);
        var opcoes = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), FlowDirection = FlowDirection.TopDown };
        opcoes.Controls.Add(mostrar);
        opcoes.Controls.Add(lembrar);
        coluna.Controls.Add(opcoes);
        coluna.Controls.Add(erro);
        coluna.Controls.Add(entrar);
        coluna.Controls.Add(cancelar);
        var direita = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        direita.Controls.Add(coluna);
        direita.Resize += (_, _) => coluna.Location = new Point(Math.Max(20, (direita.Width - coluna.Width) / 2), Math.Max(16, (direita.Height - coluna.Height) / 2));

        Controls.Add(direita);
        Controls.Add(marca);

        entrar.Click += (_, _) =>
        {
            var msg = Sessao.Entrar(usuario.Text, senha.Text);
            if (msg is null)
            {
                if (lembrar.Checked) Sessao.Lembrar(usuario.Text, senha.Text); else Sessao.Esquecer();
                DialogResult = DialogResult.OK; Close(); return;
            }
            // Senha lembrada que não vale mais (ex.: trocada): esquece para não errar de novo
            if (salvo is not null && senha.Text == salvo.Value.Senha) { Sessao.Esquecer(); salvo = null; lembrar.Checked = false; }
            erro.Text = msg;
            senha.Clear();
            senha.Focus();
        };
        AcceptButton = entrar;
        Shown += (_, _) => { coluna.Location = new Point(Math.Max(20, (direita.Width - coluna.Width) / 2), Math.Max(16, (direita.Height - coluna.Height) / 2)); (salvo is null ? (Control)usuario : entrar).Focus(); Activate(); };
    }

    /// <summary>Faixa escura com o logo e o nome do robô.</summary>
    private sealed class PainelMarca : Control
    {
        public PainelMarca() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var fundo = new LinearGradientBrush(ClientRectangle, Escuro, Color.FromArgb(30, 41, 59), LinearGradientMode.Vertical)) g.FillRectangle(fundo, ClientRectangle);

            var tam = LogicalToDeviceUnits(72);
            var y = Height / 2f - tam - LogicalToDeviceUnits(14);
            using (var ic = Visual.Tamanho(128)) g.DrawImage(ic.ToBitmap(), (Width - tam) / 2f, y, tam, tam);
            y += tam + LogicalToDeviceUnits(16);
            var centro = new StringFormat { Alignment = StringAlignment.Center };
            using var fNome = new Font("Segoe UI", 17f, FontStyle.Bold);
            using var fSub = new Font("Segoe UI", 9.5f);
            using var fRodape = new Font("Segoe UI", 8f);
            using var bBranco = new SolidBrush(Color.White);
            using var bSuave = new SolidBrush(Color.FromArgb(148, 163, 184));
            g.DrawString("Robô THEx", fNome, bBranco, new RectangleF(0, y, Width, 40), centro);
            y += fNome.GetHeight(g) + LogicalToDeviceUnits(4);
            g.DrawString("Relatórios e acessos ao Wi-Fi", fSub, bSuave, new RectangleF(0, y, Width, 24), centro);
            using (var p = new Pen(Dourado, 2f)) g.DrawLine(p, Width / 2f - 24, y + LogicalToDeviceUnits(30), Width / 2f + 24, y + LogicalToDeviceUnits(30));
            g.DrawString("Sanma Hotel", fRodape, bSuave, new RectangleF(0, Height - LogicalToDeviceUnits(34), Width, 20), centro);
        }
    }
}
