namespace BotThex.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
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
