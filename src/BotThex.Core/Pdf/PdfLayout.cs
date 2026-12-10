using System.Globalization;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;

namespace BotThex.Core.Pdf;

/// <summary>Palavra do PDF com posição. Top cresce de cima para baixo e é contínuo entre páginas.</summary>
public sealed record PdfWord(string Text, double Left, double Right, double Top, double Bottom, int Page)
{
    public double Center => (Left + Right) / 2;
    public bool IsNumber => BrNumber.TryParse(Text, out _);
}

public sealed class PdfRow
{
    public double Top { get; init; }
    public List<PdfWord> Words { get; } = new();
    public string Text => string.Join(" ", Words.Select(w => w.Text));
    public IEnumerable<PdfWord> Numbers => Words.Where(w => w.IsNumber);
    public string Label => string.Join(" ", Words.Where(w => !w.IsNumber).Select(w => w.Text)).Trim();
    public override string ToString() => $"{Top:F1}: {Text}";
}

public sealed record PdfColumn(string Key, string Name, double Left, double Right)
{
    public double Center => (Left + Right) / 2;
}

public sealed class PdfContent
{
    public List<PdfWord> Words { get; } = new();
    /// <summary>Linhas de rodapé (data de geração, "Página x de y"), separadas do conteúdo.</summary>
    public List<PdfRow> FooterRows { get; } = new();
    public double PageWidth { get; set; }
}

public static class PdfLayout
{
    /// <summary>Altura (em pontos, a partir da borda inferior) considerada rodapé.</summary>
    public const double FooterHeight = 35;

    public static PdfContent Read(string path)
    {
        var content = new PdfContent();
        double offset = 0;
        var footer = new List<PdfWord>();
        using var doc = PdfDocument.Open(path);
        foreach (var page in doc.GetPages())
        {
            content.PageWidth = page.Width;
            foreach (var w in page.GetWords())
            {
                var b = w.BoundingBox;
                var word = new PdfWord(w.Text, b.Left, b.Right, offset + (page.Height - b.Top), offset + (page.Height - b.Bottom), page.Number);
                if (b.Bottom < FooterHeight) footer.Add(word);
                else content.Words.Add(word);
            }
            offset += page.Height;
        }
        content.FooterRows.AddRange(GroupRows(footer));
        return content;
    }

    /// <summary>Agrupa palavras em linhas pela posição vertical (tolerância em pontos).</summary>
    public static List<PdfRow> GroupRows(IEnumerable<PdfWord> words, double tolerance = 3)
    {
        var rows = new List<PdfRow>();
        PdfRow? current = null;
        foreach (var w in words.OrderBy(w => w.Bottom).ThenBy(w => w.Left))
        {
            if (current is null || Math.Abs(w.Bottom - current.Top) > tolerance)
            {
                current = new PdfRow { Top = w.Bottom };
                rows.Add(current);
            }
            current.Words.Add(w);
        }
        foreach (var r in rows) r.Words.Sort((a, b) => a.Left.CompareTo(b.Left));
        return rows;
    }

    /// <summary>Transforma uma linha de cabeçalho em colunas, juntando palavras próximas ("Total" + "Bruto").</summary>
    public static List<PdfColumn> HeaderColumns(IEnumerable<PdfWord> header, double joinGap = 5)
    {
        var cols = new List<PdfColumn>();
        var group = new List<PdfWord>();
        void Flush()
        {
            if (group.Count == 0) return;
            var name = string.Join(" ", group.Select(g => g.Text));
            cols.Add(new PdfColumn(Text.Key(name), name, group[0].Left, group[^1].Right));
            group.Clear();
        }
        foreach (var w in header.OrderBy(w => w.Left))
        {
            if (group.Count > 0 && w.Left - group[^1].Right > joinGap) Flush();
            group.Add(w);
        }
        Flush();
        return cols;
    }

    /// <summary>Distribui os números de uma linha nas colunas pelo alinhamento à direita.</summary>
    public static Dictionary<string, decimal> ValuesByRightEdge(IEnumerable<PdfWord> numbers, IReadOnlyList<PdfColumn> cols, double maxDistance = 12)
    {
        var result = new Dictionary<string, decimal>();
        foreach (var n in numbers)
        {
            var col = cols.MinBy(c => Math.Abs(c.Right - n.Right));
            if (col is null || Math.Abs(col.Right - n.Right) > maxDistance) continue;
            if (BrNumber.TryParse(n.Text, out var v)) result[col.Key] = v;
        }
        return result;
    }
}

public static class BrNumber
{
    private static readonly Regex Pattern = new(@"^-?\d{1,3}(\.\d{3})*(,\d+)?$|^-?\d+(,\d+)?$", RegexOptions.Compiled);

    public static bool TryParse(string s, out decimal value)
    {
        value = 0;
        s = s.Trim();
        if (!Pattern.IsMatch(s)) return false;
        return decimal.TryParse(s.Replace(".", "").Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    public static decimal Parse(string s) => TryParse(s, out var v) ? v : throw new FormatException($"Número inválido: '{s}'");
}

public static class Text
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>"Total Líquido" -> "totalLiquido"; "%" -> "percentual"; "+" -> "ajuste".</summary>
    public static string Key(string name)
    {
        var n = name.Trim();
        if (n == "%") return "percentual";
        if (n == "+") return "ajuste";
        var parts = Slug(n).Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return n;
        return parts[0] + string.Concat(parts.Skip(1).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
    }

    /// <summary>"UH Disponível" -> "uh_disponivel".</summary>
    public static string Slug(string s)
    {
        var norm = RemoveAccents(s).ToLowerInvariant();
        norm = Regex.Replace(norm, "[^a-z0-9]+", "_");
        return norm.Trim('_');
    }

    public static string RemoveAccents(string s)
    {
        var d = s.Normalize(System.Text.NormalizationForm.FormD);
        var chars = d.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
        return new string(chars.ToArray()).Normalize(System.Text.NormalizationForm.FormC);
    }

    public static DateOnly? FindDate(string s)
    {
        var m = Regex.Match(s, @"\b(\d{2}/\d{2}/\d{4})\b");
        return m.Success && DateOnly.TryParseExact(m.Groups[1].Value, "dd/MM/yyyy", out var d) ? d : null;
    }

    /// <summary>Lê o rodapé padrão do THEx: "quinta-feira, 10 de dezembro de 2026 03:52:32".</summary>
    public static DateTime? FindLongDateTime(string s)
    {
        var m = Regex.Match(s, @"(\d{1,2}) de (\p{L}+) de (\d{4})\s+(\d{2}:\d{2}:\d{2})");
        if (!m.Success) return null;
        var mes = Array.FindIndex(PtBr.DateTimeFormat.MonthNames, x => string.Equals(x, m.Groups[2].Value, StringComparison.OrdinalIgnoreCase)) + 1;
        if (mes <= 0) return null;
        var t = TimeOnly.ParseExact(m.Groups[4].Value, "HH:mm:ss", CultureInfo.InvariantCulture);
        return new DateTime(int.Parse(m.Groups[3].Value), mes, int.Parse(m.Groups[1].Value), t.Hour, t.Minute, t.Second);
    }
}
