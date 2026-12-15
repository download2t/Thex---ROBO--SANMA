using System.Reflection;

namespace BotThex.Tray;

/// <summary>Ícone do robô (favicon do WebSanma, vários tamanhos) e ajustes de layout comuns.</summary>
internal static class Visual
{
    private static Icon? _robo;

    /// <summary>Ícone das janelas e do executável.</summary>
    public static Icon Robo => _robo ??= Carregar();

    private static Icon Carregar()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("BotThex.Tray.robo.ico");
        return s is null ? SystemIcons.Application : new Icon(s);
    }

    public static Icon Tamanho(int px) => new(Robo, px, px);

    /// <summary>
    /// Ícone da bandeja: o do robô com uma bolinha de estado no canto (azul executando, verde ok, vermelho erro; sem bolinha parado).
    /// </summary>
    public static Bitmap ComEstado(Color? cor, int px = 32)
    {
        var bmp = new Bitmap(px, px);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        using (var ic = Tamanho(px)) g.DrawIcon(ic, new Rectangle(0, 0, px, px));
        if (cor is { } c)
        {
            var d = px * 0.46f;
            var r = new RectangleF(px - d - 0.5f, px - d - 0.5f, d, d);
            using var borda = new SolidBrush(Color.White);
            g.FillEllipse(borda, RectangleF.Inflate(r, px * 0.06f, px * 0.06f));
            using var b = new SolidBrush(c);
            g.FillEllipse(b, r);
        }
        return bmp;
    }

    /// <summary>
    /// Divisão lista/detalhes: calcula quando o painel já tem o tamanho de verdade (páginas que começam escondidas
    /// criavam a divisão com o tamanho padrão e o painel de baixo ficava espremido) e não deixa a parte de baixo sumir.
    /// </summary>
    public static void DivisaoInferior(SplitContainer split, int alturaInferior, int minimoSuperior = 120)
    {
        var ajustado = false;
        void Ajustar()
        {
            if (ajustado || !split.Visible || split.Height <= 0) return;
            var inferior = split.LogicalToDeviceUnits(alturaInferior);
            var minSup = split.LogicalToDeviceUnits(minimoSuperior);
            if (split.Height < inferior + minSup + split.SplitterWidth) inferior = Math.Max(80, split.Height - minSup - split.SplitterWidth);
            try
            {
                split.Panel1MinSize = Math.Min(minSup, Math.Max(25, split.Height - inferior - split.SplitterWidth));
                split.SplitterDistance = Math.Max(split.Panel1MinSize, split.Height - inferior - split.SplitterWidth);
                split.Panel2MinSize = Math.Min(split.LogicalToDeviceUnits(Math.Min(alturaInferior, 150)), Math.Max(25, inferior));
                ajustado = true;
            }
            catch (InvalidOperationException) { /* tamanho ainda inválido: tenta no próximo redimensionamento */ }
        }
        split.SizeChanged += (_, _) => Ajustar();
        split.VisibleChanged += (_, _) => Ajustar();
        split.HandleCreated += (_, _) => split.BeginInvoke(Ajustar);
    }
}