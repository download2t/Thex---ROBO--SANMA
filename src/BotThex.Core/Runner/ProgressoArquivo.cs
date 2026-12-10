using System.Diagnostics;
using System.Text.Json;
using BotThex.Core.Config;

namespace BotThex.Core.Runner;

/// <summary>
/// Andamento da execução gravado em arquivo (work\progresso.json), para a bandeja mostrar ao vivo
/// também execuções feitas por outro processo (console / Agendador de Tarefas).
/// </summary>
public sealed record Progresso(int Pid, DateTime AtualizadoEm, RunSnapshot Snapshot, List<string> Log)
{
    /// <summary>Execução de outro processo que ainda está viva.</summary>
    public bool EmAndamentoExterno =>
        Snapshot.EmExecucao && Pid != Environment.ProcessId && ProcessoVivo(Pid);

    private static bool ProcessoVivo(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; } catch { return false; }
    }
}

public static class ProgressoArquivo
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    public static string Caminho(BotConfig cfg) => Path.Combine(cfg.PastaTrabalho, "progresso.json");

    public static void Gravar(BotConfig cfg, RunSnapshot s, IReadOnlyCollection<string> log)
    {
        try
        {
            var p = Caminho(cfg);
            var tmp = p + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new Progresso(Environment.ProcessId, DateTime.Now, s, log.ToList()), Opts));
            File.Move(tmp, p, overwrite: true);
        }
        catch { /* andamento é só informativo */ }
    }

    public static Progresso? Ler(BotConfig cfg)
    {
        try
        {
            var p = Caminho(cfg);
            if (!File.Exists(p)) return null;
            using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<Progresso>(fs, Opts);
        }
        catch { return null; }
    }
}
