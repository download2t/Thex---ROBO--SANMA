using BotThex.Core.Config;
using BotThex.Core.Envio;
using BotThex.Core.Output;
using BotThex.Core.Reports;
using BotThex.Core.Sources;

namespace BotThex.Core.Runner;

public enum EstadoJob { Aguardando, Executando, Realizado, Reenfileirado, Falhou }

public sealed record JobStatus(
    int Ordem,
    string Id,
    string Nome,
    EstadoJob Estado,
    int Tentativa,
    int MaxTentativas,
    int Rodada,
    string Detalhe,
    DateTime? Fim);

public sealed record RunSnapshot(
    DateTime Inicio,
    DateOnly DataReferencia,
    string Etapa,
    bool EmExecucao,
    IReadOnlyList<JobStatus> Jobs)
{
    public int Total => Jobs.Count;
    public int Finalizados => Jobs.Count(j => j.Estado is EstadoJob.Realizado or EstadoJob.Falhou);
    public int Realizados => Jobs.Count(j => j.Estado == EstadoJob.Realizado);
    public int Falhas => Jobs.Count(j => j.Estado == EstadoJob.Falhou);
}

/// <summary>
/// Executa os relatórios em fila. Cada relatório tem N tentativas; se todas falharem ele vai para o fim da fila
/// (até RodadasExtrasNoFimDaFila vezes) e o robô segue para o próximo.
/// </summary>
public sealed class BotRunner(BotConfig cfg, Func<IReportSource>? sourceFactory = null)
{
    private readonly object _lock = new();
    private readonly List<JobStatus> _jobs = new();
    private string _etapa = "Parado";
    private bool _emExecucao;
    private DateTime _inicio;
    private DateOnly _data;

    public event Action<RunSnapshot>? Mudou;
    public event Action<string>? Log;

    public bool EmExecucao { get { lock (_lock) return _emExecucao; } }

    /// <summary>False = não grava o progresso.json (sincronização de acessos não substitui o andamento dos relatórios na bandeja).</summary>
    public bool GravarProgresso { get; init; } = true;

    public RunSnapshot Snapshot()
    {
        lock (_lock) return new RunSnapshot(_inicio, _data, _etapa, _emExecucao, _jobs.ToList());
    }

    /// <summary>Uma execução por vez na máquina (bandeja e console disputam o mesmo login do THEx).</summary>
    public Task<RunSnapshot> ExecutarAsync(DateOnly? data = null, CancellationToken ct = default)
        => ExecutarAsync(new OpcoesExecucao(data), ct);

    public async Task<RunSnapshot> ExecutarAsync(OpcoesExecucao op, CancellationToken ct = default)
    {
        using var trava = new Semaphore(1, 1, @"Global\BotThex.Execucao");
        if (!trava.WaitOne(0))
            throw new InvalidOperationException("Outra execução do robô já está em andamento (bandeja ou console).");
        try { return await ExecutarInternoAsync(op, ct); }
        finally { trava.Release(); }
    }

    private async Task<RunSnapshot> ExecutarInternoAsync(OpcoesExecucao op, CancellationToken ct)
    {
        var data = op.Data;
        var relatorios = op.Relatorios is null
            ? cfg.RelatoriosWebSanma.Where(r => r.Ativo).ToList()
            : cfg.Relatorios.Where(r => op.Relatorios.Contains(r.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        var enviar = op.Enviar ?? cfg.EnviarAoWebSanma;
        _simularAcessos = op.SimularAcessos;
        lock (_lock)
        {
            if (_emExecucao) throw new InvalidOperationException("Já existe uma execução em andamento.");
            _emExecucao = true;
            _inicio = DateTime.Now;
            _data = data ?? DateOnly.FromDateTime(DateTime.Today.AddDays(-cfg.DiasAtras));
            _jobs.Clear();
            lock (_logRecente) _logRecente.Clear();
            for (var i = 0; i < relatorios.Count; i++)
                _jobs.Add(new JobStatus(i + 1, relatorios[i].Id, relatorios[i].Nome, EstadoJob.Aguardando, 0, cfg.TentativasPorRelatorio, 1, "", null));
        }
        LimparLogsAntigos();
        Escrever($"=== Início da execução — data de referência {_data:dd/MM/yyyy} — {relatorios.Count} relatório(s)");
        Etapa("Preparando");

        var fila = new Queue<(ReportDefinition Rel, int Rodada)>(relatorios.Select(r => (r, 1)));
        await using var source = (sourceFactory ?? (() => ReportSourceFactory.Create(cfg)))();
        Escrever($"Fonte: {source.Nome}");
        _envio = null; _envioIndisponivel = false; _enviados = 0; _envioPendentes = 0; _recusados = 0;
        if (relatorios.All(r => r.ParaAcessos)) { /* acessos: nada vai para o WebSanma */ }
        else if (!enviar) Escrever("Envio ao WebSanma desligado nesta execução — dados só gravados no PC (envie depois pelo menu 'Executar / enviar manualmente').");
        else if (!WebSanmaCredencial.Configurado) Escrever("Envio ao WebSanma não configurado — dados só gravados no PC.");
        else
        {
            _envio = new WebSanmaEnvio(cfg, Escrever);
            Escrever($"Envio ao WebSanma: {new Uri(WebSanmaCredencial.Load()!.Value.Url).Host}");
        }

        try
        {
            while (fila.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (rel, rodada) = fila.Dequeue();
                var ok = await ExecutarRelatorioAsync(source, rel, rodada, ct);
                if (ok) continue;

                if (rodada <= cfg.RodadasExtrasNoFimDaFila)
                {
                    fila.Enqueue((rel, rodada + 1));
                    Atualizar(rel.Id, j => j with { Estado = EstadoJob.Reenfileirado, Rodada = rodada + 1, Detalhe = "Não conseguiu — vai tentar de novo no fim da fila" });
                    Escrever($"{rel.Nome}: reenfileirado para o fim da fila (rodada {rodada + 1}).");
                }
                else
                {
                    Atualizar(rel.Id, j => j with { Estado = EstadoJob.Falhou, Fim = DateTime.Now });
                    Escrever($"{rel.Nome}: NÃO REALIZADO após todas as tentativas.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            Escrever("Execução cancelada.");
            foreach (var j in Snapshot().Jobs.Where(j => j.Estado is not (EstadoJob.Realizado or EstadoJob.Falhou)))
                Atualizar(j.Id, x => x with { Estado = EstadoJob.Falhou, Detalhe = "Cancelado", Fim = DateTime.Now });
        }
        finally
        {
            // Reenvia o que ficou pendente de execuções anteriores (WebSanma fora do ar etc.)
            if (_envio is not null && !_envioIndisponivel && !ct.IsCancellationRequested)
            {
                try
                {
                    var antigos = _envio.ListarPendentes().Count();
                    if (antigos > 0)
                    {
                        Etapa("Reenviando dados pendentes");
                        Escrever($"Reenviando {antigos} arquivo(s) pendente(s) de execuções anteriores…");
                        var (ok, rej, fal) = await _envio.EnviarPendentesAsync(ct);
                        _enviados += ok; _recusados += rej; _envioPendentes += fal;
                    }
                }
                catch (Exception ex) { Escrever($"Reenvio de pendentes falhou: {ex.Message}"); }
            }
            if (_envio is not null)
                Escrever($"=== Envio ao WebSanma: {_enviados} enviado(s)" + (_envioPendentes > 0 ? $", {_envioPendentes} pendente(s) (reenvio na próxima execução)" : "") + (_recusados > 0 ? $", {_recusados} RECUSADO(S)" : "") + ".");
            var snap = Snapshot();
            Escrever($"=== Fim: {snap.Realizados}/{snap.Total} realizados, {snap.Falhas} não realizados.");
            lock (_lock)
            {
                _emExecucao = false;
                _etapa = snap.Falhas == 0 ? "Concluído" : $"Concluído com {snap.Falhas} falha(s)";
            }
            Notificar();
        }
        return Snapshot();
    }

    private async Task<bool> ExecutarRelatorioAsync(IReportSource source, ReportDefinition rel, int rodada, CancellationToken ct)
    {
        Etapa($"{rel.Nome}");
        for (var tentativa = 1; tentativa <= cfg.TentativasPorRelatorio; tentativa++)
        {
            ct.ThrowIfCancellationRequested();
            var t = tentativa;
            void Passo(string msg)
            {
                Atualizar(rel.Id, j => j with { Estado = EstadoJob.Executando, Tentativa = t, Rodada = rodada, Detalhe = msg });
                Escrever($"{rel.Nome} [{t}/{cfg.TentativasPorRelatorio}] {msg}");
            }

            string? arquivo = null;
            try
            {
                Passo("Iniciando");
                var parser = ReportParsers.Get(rel.Id)
                    ?? throw new NotSupportedException($"Leitor do relatório '{rel.Nome}' ainda não implementado.");

                if (rel.ParaAcessos && !_simularAcessos && !Acessos.UnifiCredencial.Configurado)
                    throw new NotSupportedException("UniFi não configurado (Acessos > Configurar UniFi).");
                await source.PrepararAsync(Passo, ct);
                arquivo = await source.BaixarAsync(rel, _data, Passo, ct);

                Passo($"Lendo {Path.GetFileName(arquivo)}");
                var resultado = parser.Parse(arquivo, _data);
                foreach (var a in resultado.Avisos) Escrever($"{rel.Nome}: AVISO — {a}");
                // No THEx pedimos a data: se veio outra, o filtro falhou → tenta de novo
                if (source.ApagarArquivoDepois && rel.ValidarData && resultado.DataReferencia != _data)
                    throw new ReportFormatException($"Relatório veio com data {resultado.DataReferencia:dd/MM/yyyy}, esperado {_data:dd/MM/yyyy}.");

                if (rel.ParaAcessos)
                {
                    // Hóspedes na Casa → vouchers do Wi-Fi. Não grava JSON nem envia (dados pessoais ficam só no registro local).
                    Passo("Sincronizando acessos ao Wi-Fi");
                    var servico = new Acessos.AcessosServico(cfg, Escrever);
                    var sync = await servico.SincronizarHospedesAsync(Reports.Especificos.HospedesCasaParser.Reservas(resultado), DateTime.Now, _simularAcessos, ct);
                    foreach (var a in sync.Avisos) Escrever($"{rel.Nome}: AVISO — {a}");
                    Atualizar(rel.Id, j => j with { Estado = EstadoJob.Realizado, Tentativa = t, Detalhe = sync.ToString(), Fim = DateTime.Now });
                    Escrever($"{rel.Nome}: REALIZADO → {(_simularAcessos ? "[simulação] " : "")}{sync} · {Reports.Especificos.HospedesCasaParser.Reservas(resultado).Sum(x => x.Hospedes.Count)} hóspede(s) no relatório");
                    return true;
                }

                Passo("Gravando dados");
                var saida = JsonOutput.Save(resultado, cfg.PastaSaida);
                var envioTxt = await EnviarAsync(saida, Passo, ct);

                var detalhe = $"Dados de {resultado.DataReferencia:dd/MM/yyyy}" + (resultado.Avisos.Count > 0 ? $" · {resultado.Avisos.Count} aviso(s)" : "");
                if (resultado.DataReferencia != _data)
                    detalhe += $" · ATENÇÃO: esperado {_data:dd/MM/yyyy}";
                if (envioTxt is not null) detalhe += " · " + envioTxt;
                Atualizar(rel.Id, j => j with { Estado = EstadoJob.Realizado, Tentativa = t, Detalhe = detalhe, Fim = DateTime.Now });
                Escrever($"{rel.Nome}: REALIZADO → {saida}");
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                var evid = await source.RegistrarFalhaAsync(rel, cfg.PastaLogs);
                Escrever($"{rel.Nome} [{t}/{cfg.TentativasPorRelatorio}] ERRO: {ex.Message}" + (evid is null ? "" : $" (print: {evid})"));
                Atualizar(rel.Id, j => j with { Estado = EstadoJob.Executando, Tentativa = t, Detalhe = $"Erro: {ex.Message}" });

                // Erros que repetir não resolve: não gasta as outras tentativas
                if (ex is NotSupportedException || (ex is ReportFormatException && !source.ApagarArquivoDepois)) break;
                if (tentativa < cfg.TentativasPorRelatorio)
                    await Task.Delay(TimeSpan.FromSeconds(cfg.EsperaEntreTentativasSeg), ct);
            }
            finally
            {
                if (arquivo is not null && source.ApagarArquivoDepois)
                    try
                    {
                        if (cfg.ManterArquivosBaixados && File.Exists(arquivo))
                        {
                            var dest = Path.Combine(cfg.PastaBrutos, _data.ToString("yyyy-MM-dd"));
                            Directory.CreateDirectory(dest);
                            File.Move(arquivo, Path.Combine(dest, rel.Id + Path.GetExtension(arquivo)), overwrite: true);
                        }
                        else File.Delete(arquivo);
                    }
                    catch { }
            }
        }
        return false;
    }

    // ---------------- Envio ao WebSanma ----------------

    private bool _simularAcessos;
    private WebSanmaEnvio? _envio;
    private bool _envioIndisponivel;
    private int _enviados, _envioPendentes, _recusados;

    /// <summary>
    /// Envia o JSON recém-gravado. Falha de envio NÃO derruba o relatório: o arquivo fica pendente e é reenviado
    /// no fim desta execução ou na próxima. Se o WebSanma estiver fora, não insiste nos demais (evita esperar à toa).
    /// </summary>
    private async Task<string?> EnviarAsync(string jsonPath, Action<string> passo, CancellationToken ct)
    {
        if (_envio is null) return null;
        if (_envioIndisponivel) { _envioPendentes++; return "envio pendente"; }
        passo("Enviando ao WebSanma");
        var r = await _envio.EnviarArquivoAsync(jsonPath, ct, tentativas: 1);
        switch (r.Resultado)
        {
            case ResultadoEnvio.Enviado:
                _enviados++; passo("Enviado ao WebSanma"); return "enviado ✔";
            case ResultadoEnvio.Rejeitado:
                _recusados++; Escrever($"RECUSADO pelo WebSanma: {r.Mensagem}");
                if (r.Http is 401 or 403 or 404) _envioIndisponivel = true; // chave/endereço errados: os outros também vão falhar
                return "RECUSADO pelo WebSanma";
            default:
                _envioPendentes++; _envioIndisponivel = true;
                Escrever($"WebSanma indisponível ({r.Mensagem}) — os dados ficam pendentes e serão reenviados.");
                return "envio pendente";
        }
    }

    private void Etapa(string etapa)
    {
        lock (_lock) _etapa = etapa;
        Notificar();
    }

    private void Atualizar(string id, Func<JobStatus, JobStatus> f)
    {
        lock (_lock)
        {
            var i = _jobs.FindIndex(j => j.Id == id);
            if (i >= 0) _jobs[i] = f(_jobs[i]);
        }
        Notificar();
    }

    private readonly Queue<string> _logRecente = new();

    /// <summary>Avisa a interface e grava o andamento em arquivo (para a bandeja ver execuções do console).</summary>
    private void Notificar()
    {
        var s = Snapshot();
        string[] log; lock (_logRecente) log = _logRecente.ToArray();
        if (GravarProgresso) ProgressoArquivo.Gravar(cfg, s, log);
        Mudou?.Invoke(s);
    }

    private void Escrever(string msg)
    {
        var linha = $"{DateTime.Now:HH:mm:ss} {msg}";
        lock (_logRecente) { _logRecente.Enqueue(linha); while (_logRecente.Count > 300) _logRecente.Dequeue(); }
        try { File.AppendAllText(Path.Combine(cfg.PastaLogs, $"bot_{DateTime.Today:yyyyMMdd}.log"), linha + Environment.NewLine); } catch { }
        Log?.Invoke(linha);
    }

    private void LimparLogsAntigos()
    {
        try
        {
            foreach (var f in new DirectoryInfo(cfg.PastaLogs).EnumerateFiles())
                if (f.LastWriteTime < DateTime.Now.AddDays(-cfg.DiasManterLogs)) f.Delete();
        }
        catch { }
    }
}

/// <summary>O que executar: data de referência (null = hoje − DiasAtras), relatórios (null = os ativos) e se envia ao WebSanma (null = configuração).</summary>
public sealed record OpcoesExecucao(DateOnly? Data = null, IReadOnlyCollection<string>? Relatorios = null, bool? Enviar = null, bool SimularAcessos = false);