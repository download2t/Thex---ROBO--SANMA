namespace BotThex.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Documentação/teste: BotThex.Tray.exe --capturar-telas <pasta> → salva PNG das janelas e sai (não grava nada)
        if (args.Length == 2 && args[0] == "--capturar-telas")
        {
            ApplicationConfiguration.Initialize();
            var cfg = BotThex.Core.Config.BotConfig.Load();
            Directory.CreateDirectory(args[1]);
            foreach (var (nome, form) in new (string, Form)[]
                     { ("configuracoes", new ConfiguracoesForm(cfg)), ("execucao-manual", new ExecucaoManualForm(cfg, true)) })
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-5000, -5000);
                form.ShowInTaskbar = false;
                form.Show();
                Application.DoEvents();
                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                bmp.Save(Path.Combine(args[1], nome + ".png"));
                form.Close();
            }
            return;
        }

        using var mutex = new Mutex(true, @"Local\BotThex.Tray", out var primeiro);
        if (!primeiro)
        {
            MessageBox.Show("O Robô THEx já está rodando (veja o ícone perto do relógio).", "Robô THEx", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
    }
}
