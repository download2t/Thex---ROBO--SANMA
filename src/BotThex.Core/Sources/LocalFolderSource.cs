using BotThex.Core.Config;

namespace BotThex.Core.Sources;

/// <summary>Modo de teste: usa arquivos já exportados manualmente em PastaLocal (ex.: D:\tmp\thex\RDS.pdf). Nunca apaga.</summary>
public sealed class LocalFolderSource(BotConfig cfg) : IReportSource
{
    private static readonly string[] Extensoes = { ".pdf", ".xlsx", ".xls", ".csv" };

    public string Nome => $"Pasta local ({cfg.PastaLocal})";
    public bool ApagarArquivoDepois => false;

    public Task PrepararAsync(Action<string> etapa, CancellationToken ct)
    {
        if (!Directory.Exists(cfg.PastaLocal))
            throw new DirectoryNotFoundException($"Pasta local não existe: {cfg.PastaLocal}");
        return Task.CompletedTask;
    }

    public Task<string> BaixarAsync(ReportDefinition relatorio, DateOnly data, Action<string> etapa, CancellationToken ct)
    {
        etapa($"Procurando '{relatorio.ArquivoPadrao}' em {cfg.PastaLocal}");
        var arquivo = new DirectoryInfo(cfg.PastaLocal)
            .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
            .Where(f => Extensoes.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)
                        && f.Name.Contains(relatorio.ArquivoPadrao, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTime)
            .FirstOrDefault()
            ?? throw new FileNotFoundException($"Nenhum arquivo com '{relatorio.ArquivoPadrao}' no nome em {cfg.PastaLocal}.");
        return Task.FromResult(arquivo.FullName);
    }

    public Task<string?> RegistrarFalhaAsync(ReportDefinition relatorio, string pastaLogs) => Task.FromResult<string?>(null);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
