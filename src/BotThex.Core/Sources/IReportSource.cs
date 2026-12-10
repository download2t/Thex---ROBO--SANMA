using BotThex.Core.Config;

namespace BotThex.Core.Sources;

/// <summary>De onde vêm os arquivos dos relatórios.</summary>
public interface IReportSource : IAsyncDisposable
{
    string Nome { get; }
    /// <summary>Se true, o arquivo baixado é apagado depois de lido (não guardamos o original).</summary>
    bool ApagarArquivoDepois { get; }
    /// <summary>Abre navegador / faz login. Chamado antes de cada tentativa; deve ser barato se já estiver pronto.</summary>
    Task PrepararAsync(Action<string> etapa, CancellationToken ct);
    /// <summary>Baixa o relatório da data e devolve o caminho do arquivo.</summary>
    Task<string> BaixarAsync(ReportDefinition relatorio, DateOnly data, Action<string> etapa, CancellationToken ct);
    /// <summary>Guarda evidência da falha (print da tela). Retorna caminho ou null.</summary>
    Task<string?> RegistrarFalhaAsync(ReportDefinition relatorio, string pastaLogs);
}

public static class ReportSourceFactory
{
    public static IReportSource Create(BotConfig cfg) =>
        cfg.UsaThex ? new ThexSource(cfg) : new LocalFolderSource(cfg);
}
