using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using BotThex.Core.Reports;

namespace BotThex.Core.Output;

public static class JsonOutput
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(ParsedReport report) => JsonSerializer.Serialize<object>(report, Options);

    /// <summary>Grava em {pastaSaida}/{dataReferencia}/{relatorio}.json. Depois isso vira o envio para a API do WebSanma.</summary>
    public static string Save(ParsedReport report, string pastaSaida)
    {
        var dir = Path.Combine(pastaSaida, report.DataReferencia.ToString("yyyy-MM-dd"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{report.Relatorio}.json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Serialize(report));
        File.Move(tmp, path, overwrite: true);
        return path;
    }
}
