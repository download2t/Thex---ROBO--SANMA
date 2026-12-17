using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text.Json;
using BotThex.Core.Config;
using BotThex.Core.Runner;

namespace BotThex.Tray;

/// <summary>Ícone na bandeja + agendamento diário + janela de progresso.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly BotConfig _cfg;
    private readonly BotRunner _runner;
    private readonly NotifyIcon _icon;
    private readonly ProgressForm _form;
    private readonly System.Windows.Forms.Timer _agendador;
    private readonly System.Windows.Forms.Timer _monitor;
    private bool _externoAtivo;
    private string _externoUltimoLog = "";
    private readonly SynchronizationContext _ui;
    private readonly string _estadoPath;
    private readonly ToolStripMenuItem _miExecutar;
    private readonly ToolStripMenuItem _miManual;
    private readonly ToolStripMenuItem _miAuto;
    private CancellationTokenSource? _cts;
    private Icon? _iconeAtual;
    // Acessos (Wi-Fi): executor próprio (não mexe no andamento dos relatórios) + coleta de conexões
    private readonly BotRunner _acessosRunner;
    private readonly System.Windows.Forms.Timer _coletor;
    private bool _sincronizandoAcessos, _coletando;
    private CancellationTokenSource? _ctsAcessos;
    private readonly System.Windows.Forms.Timer _inatividade = new() { Interval = 30_000 };
    private DateTime? _ultimaSyncAcessos;
    private string _ultimoResultadoAcessos = "";
    private DateTime _proximaSyncAcessos = DateTime.Now.AddMinutes(1);

    public TrayApp()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _cfg = BotConfig.Load();
        _estadoPath = Path.Combine(_cfg.PastaTrabalho, "estado.json");
        _runner = new BotRunner(_cfg);

        _form = new ProgressForm(_cfg);
        _form.ExecutarClicado += (_, _) => ExecutarAgora();
        _form.CancelarClicado += (_, _) => _cts?.Cancel();
        _form.ManualClicado += (_, _) => ExecucaoManual();
        _form.ConfigClicado += (_, _) => Configuracoes();
        _form.Acessos.SincronizarClicado += (_, _) => SincronizarAcessos(manual: true);
        _form.Acessos.ConfigurarClicado += (_, _) => ConfigurarAcessos();
        _form.Sincronizacao.SincronizarThexClicado += (_, _) => SincronizarAcessos(manual: true);
        _form.Sincronizacao.AplicarPdf = SincronizarPdfAsync;
        _form.Sincronizacao.AutomaticoAlterado += (_, _) =>
        {
            if (_cfg.Acessos.Ativo) _proximaSyncAcessos = DateTime.Now.AddMinutes(Math.Max(10, _cfg.Acessos.IntervaloMinutos));
            AtualizarStatusAcessos();
        };
        _form.PaginaMudou += p =>
        {
            if (p == ProgressForm.Pagina.Acessos) { AtualizarStatusAcessos(); _form.Acessos.Recarregar(); }
            if (p == ProgressForm.Pagina.Sincronizacao) { _form.Sincronizacao.Recarregar(); AtualizarStatusAcessos(); }
        };

        _acessosRunner = new BotRunner(_cfg) { GravarProgresso = false };
        _acessosRunner.Log += l => LogAcessos(l);

        _miExecutar = new ToolStripMenuItem("Executar agora", null, Protegido(() => ExecutarAgora()));
        _miManual = new ToolStripMenuItem("Executar / enviar manualmente...", null, Protegido(ExecucaoManual));
        _miAuto = new ToolStripMenuItem("Execução automática", null, Protegido(AlternarAutomatico)) { Checked = _cfg.ModoAutomatico };
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Abrir o robô", null, Protegido(() => MostrarJanela())) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(_miExecutar);
        menu.Items.Add(_miManual);
        menu.Items.Add(_miAuto);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Acessos ao Wi-Fi", null, Protegido(() => MostrarJanela(ProgressForm.Pagina.Acessos)));
        menu.Items.Add("Histórico de vouchers", null, Protegido(() => MostrarJanela(ProgressForm.Pagina.Historico)));
        menu.Items.Add("Sincronizar acessos agora", null, Protegido(() => SincronizarAcessos(manual: true)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Configurações...", null, Protegido(Configuracoes));
        menu.Items.Add("Configurar acesso ao THEx...", null, Protegido(ConfigurarAcesso));
        menu.Items.Add("Configurar envio ao WebSanma...", null, Protegido(ConfigurarEnvio));
        menu.Items.Add("Enviar dados pendentes agora", null, Protegido(EnviarPendentes));
        menu.Items.Add("Abrir pasta de dados", null, Protegido(() => AbrirPasta(_cfg.PastaSaida)));
        menu.Items.Add("Abrir pasta de logs", null, Protegido(() => AbrirPasta(_cfg.PastaLogs)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Encerrar o robô", null, Protegido(Sair));

        _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left && Sessao.Garantir()) MostrarJanela(); };
        _icon.BalloonTipClicked += (_, _) => { if (Sessao.Garantir()) MostrarJanela(); };

        // Login: sair pelo menu lateral ou 15 min sem usar o computador → fecha a janela e registra no histórico
        _form.SairClicado += (_, _) => Sessao.Sair();
        string? logado = null;
        Sessao.Mudou += () =>
        {
            var agora = Sessao.Atual?.Login;
            try
            {
                var db = new BotThex.Core.Acessos.AcessosDb(_cfg.Acessos.Pasta(_cfg));
                if (agora is not null) db.Evento("Login", null, $"{agora} entrou no robô (Windows: {Environment.UserName})", $"{agora} ({Environment.UserName})");
                else if (logado is not null) db.Evento("Logout", null, $"{logado} saiu do robô", $"{logado} ({Environment.UserName})");
            }
            catch { /* histórico indisponível não impede o login */ }
            logado = agora;
            if (agora is null) _form.Hide();
        };
        _inatividade.Tick += (_, _) => { if (Sessao.Logado && Sessao.TempoOcioso() > Sessao.Inatividade) Sessao.Sair(); };
        _inatividade.Start();

        _runner.Mudou += s => _ui.Post(_ => AoMudar(s), null);
        _runner.Log += l => _ui.Post(_ => _form.AdicionarLog(l), null);

        MostrarOcioso();

        _agendador = new System.Windows.Forms.Timer { Interval = 30_000 };
        _agendador.Tick += (_, _) => VerificarAgenda();
        _agendador.Start();

        // Acompanha execuções feitas por outro processo (console / Agendador de Tarefas)
        _monitor = new System.Windows.Forms.Timer { Interval = 1_000 };
        _monitor.Tick += (_, _) => MonitorarExterno();
        _monitor.Start();
        MostrarUltimaExecucaoGravada();

        _coletor = new System.Windows.Forms.Timer { Interval = Math.Max(2, _cfg.Acessos.ColetarConexoesMinutos) * 60_000 };
        _coletor.Tick += (_, _) => ColetarConexoes();
        _coletor.Start();
        AtualizarStatusAcessos();

        if (_cfg.UsaThex && !CredentialStore.Exists())
            _icon.ShowBalloonTip(8000, "Robô THEx", "Configure o usuário do THEx: clique com o botão direito no ícone > Configurar acesso.", ToolTipIcon.Warning);
    }

    // ---------- Agenda ----------

    private void MostrarOcioso()
    {
        AtualizarIcone(EstadoIcone.Parado, _cfg.ModoAutomatico ? $"Robô THEx — próxima execução {ProximaExecucao():dd/MM HH:mm}" : "Robô THEx — automático desligado");
        _form.MostrarOcioso(ProximaExecucao(), (_cfg.UsaThex ? "TOTVS THEx" : $"Pasta local ({_cfg.PastaLocal})")
            + (!BotThex.Core.Envio.WebSanmaCredencial.Configurado ? " · Envio: não configurado"
               : _cfg.EnviarAoWebSanma ? " · Envio: WebSanma (automático)" : " · Envio: WebSanma (manual)"));
    }

    private string TextoAgenda() => _cfg.ModoAutomatico
        ? $"Automático: todo dia às {_cfg.HorarioExecucao}, dados de {_cfg.DiasAtras} dia(s) antes."
        : "Automático desligado.";

    private DateTime? ProximaExecucao()
    {
        if (!_cfg.ModoAutomatico) return null;
        var hoje = DateTime.Today.Add(_cfg.Horario.ToTimeSpan());
        return UltimaExecucao() >= DateOnly.FromDateTime(DateTime.Today) || DateTime.Now > hoje.AddHours(12) ? hoje.AddDays(1) : hoje;
    }

    private void VerificarAgenda()
    {
        VerificarAcessos();
        if (_runner.EmExecucao || _externoAtivo || _ocupado || !_cfg.ModoAutomatico) return;
        var agora = DateTime.Now;
        var horarioHoje = DateTime.Today.Add(_cfg.Horario.ToTimeSpan());
        // Roda se já passou do horário de hoje e ainda não rodou hoje (se o PC estava desligado, roda quando ligar — até 12h depois)
        if (agora >= horarioHoje && agora < horarioHoje.AddHours(12) && UltimaExecucao() < DateOnly.FromDateTime(DateTime.Today))
            ExecutarAgora(automatico: true);
    }

    private DateOnly UltimaExecucao()
    {
        try
        {
            if (File.Exists(_estadoPath))
                return JsonSerializer.Deserialize<Estado>(File.ReadAllText(_estadoPath))?.UltimaExecucao ?? DateOnly.MinValue;
        }
        catch { }
        return DateOnly.MinValue;
    }

    private void GravarUltimaExecucao()
    {
        try { File.WriteAllText(_estadoPath, JsonSerializer.Serialize(new Estado(DateOnly.FromDateTime(DateTime.Today)))); } catch { }
    }

    private sealed record Estado(DateOnly UltimaExecucao);

    // ---------- Execução ----------

    /// <summary>Execução padrão (agenda ou "Executar agora"): relatórios ativos, dados de hoje − DiasAtras.</summary>
    private void ExecutarAgora(bool automatico = false)
    {
        // Agendada: se estiver ocupado, tenta de novo no próximo minuto (sem abrir janela nem pedir login)
        if (automatico ? Ocupado(mostrar: false) : Ocupado()) return;
        GravarUltimaExecucao();
        Executar([new OpcoesExecucao()]);
    }

    private bool _ocupado;

    private bool Ocupado(bool mostrar = true)
    {
        if (!_runner.EmExecucao && !_externoAtivo && !_ocupado && !_enviandoPendentes && !_sincronizandoAcessos) return false;
        if (!mostrar) return true;
        if (_sincronizandoAcessos) _icon.ShowBalloonTip(4000, "Robô THEx", "Sincronização dos acessos ao Wi-Fi em andamento — tente de novo em instantes.", ToolTipIcon.Info);
        MostrarJanela();
        return true;
    }

    /// <summary>Roda uma ou mais execuções em sequência (várias datas = uma por dia).</summary>
    private async void Executar(IReadOnlyList<OpcoesExecucao> execucoes)
    {
        _ocupado = true;
        _cts = new CancellationTokenSource();
        _miExecutar.Enabled = _miManual.Enabled = false;
        _form.LimparLog();
        try
        {
            int ok = 0, total = 0;
            var falhas = new List<string>();
            foreach (var op in execucoes)
            {
                _cts.Token.ThrowIfCancellationRequested();
                var snap = await Task.Run(() => _runner.ExecutarAsync(op, _cts.Token));
                ok += snap.Realizados; total += snap.Total;
                falhas.AddRange(snap.Jobs.Where(j => j.Estado == EstadoJob.Falhou).Select(j => execucoes.Count > 1 ? $"{j.Nome} ({snap.DataReferencia:dd/MM})" : j.Nome));
            }
            var msg = falhas.Count == 0
                ? $"{ok}/{total} relatórios realizados."
                : $"{ok}/{total} realizados · {falhas.Count} não realizado(s): " + string.Join(", ", falhas);
            _icon.ShowBalloonTip(8000, "Robô THEx — execução concluída", msg, falhas.Count == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        catch (OperationCanceledException)
        {
            _form.AdicionarLog($"{DateTime.Now:HH:mm:ss} Execução cancelada.");
        }
        catch (Exception ex)
        {
            _form.AdicionarLog($"{DateTime.Now:HH:mm:ss} ERRO GERAL: {ex.Message}");
            AtualizarIcone(EstadoIcone.Erro, "Robô THEx — erro na execução");
            _icon.ShowBalloonTip(8000, "Robô THEx", $"Erro: {ex.Message}", ToolTipIcon.Error);
        }
        finally
        {
            _miExecutar.Enabled = _miManual.Enabled = true;
            _cts.Dispose();
            _cts = null;
            _ocupado = false;
        }
    }

    // ---------- Manual e configurações ----------

    private void ExecucaoManual()
    {
        if (Ocupado()) return;
        using var f = new ExecucaoManualForm(_cfg, BotThex.Core.Envio.WebSanmaCredencial.Configurado);
        if (f.ShowDialog() != DialogResult.OK) return;
        var datas = Enumerable.Range(0, f.Ate.DayNumber - f.De.DayNumber + 1).Select(i => f.De.AddDays(i)).ToList();
        MostrarJanela();
        if (f.Acao == AcaoManual.SoEnviar) { EnviarDatas(datas, f.Relatorios); return; }
        Executar(datas.Select(d => new OpcoesExecucao(d, f.Relatorios, f.Acao == AcaoManual.BaixarEEnviar)).ToList());
    }

    private async void EnviarDatas(IReadOnlyList<DateOnly> datas, IReadOnlyList<string> relatorios)
    {
        _enviandoPendentes = true;
        _miExecutar.Enabled = _miManual.Enabled = false;
        void Log(string m) => _ui.Post(_ => _form.AdicionarLog($"{DateTime.Now:HH:mm:ss} {m}"), null);
        try
        {
            var envio = new BotThex.Core.Envio.WebSanmaEnvio(_cfg, Log);
            var arquivos = datas.SelectMany(d => envio.ListarDaData(d, relatorios)).ToList();
            var periodo = datas.Count == 1 ? $"{datas[0]:dd/MM/yyyy}" : $"{datas[0]:dd/MM} a {datas[^1]:dd/MM/yyyy}";
            if (arquivos.Count == 0)
            {
                Log($"Nada baixado para {periodo} nesses relatórios — use \"Só baixar\" ou \"Baixar e enviar\" primeiro.");
                return;
            }
            var faltando = datas.SelectMany(d => relatorios.Where(r => !envio.ListarDaData(d, [r]).Any()).Select(r => $"{r} ({d:dd/MM})")).ToList();
            if (faltando.Count > 0) Log($"Sem dados baixados (não serão enviados): {string.Join(", ", faltando)}");
            Log($"Enviando {arquivos.Count} arquivo(s) de {periodo}…");
            var (ok, rej, fal) = await Task.Run(() => envio.EnviarListaAsync(arquivos));
            var msg = $"{ok} enviado(s)" + (fal > 0 ? $", {fal} pendente(s)" : "") + (rej > 0 ? $", {rej} recusado(s)" : "");
            Log("Envio manual: " + msg + ".");
            _icon.ShowBalloonTip(6000, "Robô THEx — envio ao WebSanma", msg, fal + rej == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        catch (Exception ex) { Log($"Erro no envio: {ex.Message}"); }
        finally { _enviandoPendentes = false; _miExecutar.Enabled = _miManual.Enabled = true; }
    }

    private void Configuracoes()
    {
        if (Ocupado()) return;
        using var f = new ConfiguracoesForm(_cfg);
        if (f.ShowDialog() != DialogResult.OK) return;
        _miAuto.Checked = _cfg.ModoAutomatico;
        MostrarOcioso();
        _form.AdicionarLog($"{DateTime.Now:HH:mm:ss} Configurações salvas. {TextoAgenda()} Envio {(_cfg.EnviarAoWebSanma ? "automático" : "manual")}. {_cfg.RelatoriosWebSanma.Count(r => r.Ativo)} relatório(s).");
    }

    private void AlternarAutomatico()
    {
        _cfg.ModoAutomatico = !_cfg.ModoAutomatico;
        try { _cfg.SalvarPreferencias(); }
        catch (Exception ex) { _cfg.ModoAutomatico = !_cfg.ModoAutomatico; MessageBox.Show($"Não consegui gravar: {ex.Message}", "Robô THEx"); return; }
        _miAuto.Checked = _cfg.ModoAutomatico;
        if (!_runner.EmExecucao && !_externoAtivo) MostrarOcioso();
        _form.AdicionarLog($"{DateTime.Now:HH:mm:ss} {TextoAgenda()}");
        _icon.ShowBalloonTip(4000, "Robô THEx", TextoAgenda(), ToolTipIcon.Info);
    }

    private void AoMudar(RunSnapshot s)
    {
        _form.Atualizar(s, s.EmExecucao ? null : ProximaExecucao());
        var atual = s.Jobs.FirstOrDefault(j => j.Estado == EstadoJob.Executando);
        if (s.EmExecucao)
            AtualizarIcone(EstadoIcone.Executando, $"Robô THEx — {s.Finalizados}/{s.Total}" + (atual is null ? "" : $" · {atual.Nome}"));
        else if (s.Falhas > 0)
            AtualizarIcone(EstadoIcone.Erro, $"Robô THEx — {s.Realizados}/{s.Total} ok, {s.Falhas} falha(s)");
        else
            AtualizarIcone(EstadoIcone.Ok, $"Robô THEx — {s.Realizados}/{s.Total} ok · próxima {ProximaExecucao():dd/MM HH:mm}");
    }

    // ---------- Execução de outro processo ----------

    private void MonitorarExterno()
    {
        if (_runner.EmExecucao) return;
        var p = ProgressoArquivo.Ler(_cfg);
        if (p is null) return;
        if (p.EmAndamentoExterno)
        {
            if (!_externoAtivo) { _externoAtivo = true; _miExecutar.Enabled = _miManual.Enabled = false; _externoUltimoLog = ""; }
            AoMudar(p.Snapshot);
            AtualizarLogExterno(p);
        }
        else if (_externoAtivo)
        {
            // Terminou (ou o processo foi encerrado): mostra o resultado final
            _externoAtivo = false;
            _miExecutar.Enabled = _miManual.Enabled = true;
            AoMudar(p.Snapshot with { EmExecucao = false });
            AtualizarLogExterno(p);
        }
    }

    private void AtualizarLogExterno(Progresso p)
    {
        var assinatura = p.Log.Count + "|" + p.Log.LastOrDefault();
        if (assinatura == _externoUltimoLog) return;
        _externoUltimoLog = assinatura;
        _form.DefinirLog(p.Log);
    }

    /// <summary>Ao abrir a bandeja, mostra o resultado da última execução (de qualquer processo).</summary>
    private void MostrarUltimaExecucaoGravada()
    {
        var p = ProgressoArquivo.Ler(_cfg);
        if (p is null || p.Snapshot.Total == 0 || p.EmAndamentoExterno) return;
        AoMudar(p.Snapshot with { EmExecucao = false });
        _form.DefinirLog(p.Log);
    }

    // ---------- Ações do menu ----------

    /// <summary>Ação do menu da bandeja que exige login (pede usuário e senha se a sessão não estiver aberta).</summary>
    private static EventHandler Protegido(Action acao) => (_, _) => { if (Sessao.Garantir()) acao(); };

    private void MostrarJanela(ProgressForm.Pagina? pagina = null)
    {
        if (!Sessao.Garantir()) return;
        if (pagina is not null) _form.MostrarPagina(pagina.Value);
        // Abrindo (estava escondida na bandeja): aparece no centro da tela. Já aberta: fica onde o usuário deixou.
        if (!_form.Visible || _form.WindowState == FormWindowState.Minimized)
        {
            if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
            if (_form.WindowState == FormWindowState.Normal) _form.Centralizar();
        }
        _form.Show();
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        _form.Activate();
    }

    private void ConfigurarAcesso()
    {
        using var f = new CredentialsForm();
        f.ShowDialog();
    }

    private void ConfigurarEnvio()
    {
        using var f = new EnvioForm();
        if (f.ShowDialog() == DialogResult.OK)
            _form.AdicionarLog($"{DateTime.Now:HH:mm:ss} " + (BotThex.Core.Envio.WebSanmaCredencial.Configurado
                ? "Envio ao WebSanma configurado." : "Envio ao WebSanma removido — dados só gravados no PC."));
    }

    private bool _enviandoPendentes;

    private async void EnviarPendentes()
    {
        if (Ocupado()) return;
        if (!BotThex.Core.Envio.WebSanmaCredencial.Configurado) { ConfigurarEnvio(); return; }
        _enviandoPendentes = true;
        MostrarJanela();
        void Log(string m) => _ui.Post(_ => _form.AdicionarLog($"{DateTime.Now:HH:mm:ss} {m}"), null);
        try
        {
            var envio = new BotThex.Core.Envio.WebSanmaEnvio(_cfg, Log);
            var qtd = envio.ListarPendentes().Count();
            Log(qtd == 0 ? "Nenhum dado pendente de envio." : $"Enviando {qtd} arquivo(s) pendente(s)…");
            if (qtd == 0) return;
            var (ok, rej, fal) = await Task.Run(() => envio.EnviarPendentesAsync());
            var msg = $"{ok} enviado(s)" + (fal > 0 ? $", {fal} ainda pendente(s)" : "") + (rej > 0 ? $", {rej} recusado(s)" : "");
            Log("Envio de pendentes: " + msg + ".");
            _icon.ShowBalloonTip(6000, "Robô THEx — envio ao WebSanma", msg, fal + rej == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        catch (Exception ex) { Log($"Erro no envio: {ex.Message}"); }
        finally { _enviandoPendentes = false; }
    }

    private static void AbrirPasta(string p)
    {
        Directory.CreateDirectory(p);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{p}\"") { UseShellExecute = true });
    }

    private void Sair()
    {
        if ((_runner.EmExecucao || _sincronizandoAcessos || _enviandoPendentes) &&
            MessageBox.Show(_sincronizandoAcessos && !_runner.EmExecucao
                    ? "A sincronização dos acessos ao Wi-Fi está em andamento. Encerrar mesmo assim? (ela roda de novo quando o robô voltar)"
                    : "Há uma execução em andamento. Encerrar mesmo assim?",
                "Robô THEx", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        _cts?.Cancel();
        _ctsAcessos?.Cancel();
        _inatividade.Stop();
        _agendador.Stop();
        _coletor.Stop();
        _icon.Visible = false;
        _form.FecharDeVerdade();
        ExitThread();
    }

    // ---------- Acessos ao Wi-Fi ----------

    private void VerificarAcessos()
    {
        if (!_cfg.Acessos.Ativo || !BotThex.Core.Acessos.UnifiCredencial.Configurado || !_cfg.UsaThex) return;
        if (DateTime.Now < _proximaSyncAcessos) return;
        // Relatórios têm prioridade: se o robô estiver ocupado, tenta de novo no próximo minuto
        if (_runner.EmExecucao || _externoAtivo || _ocupado || _enviandoPendentes || _sincronizandoAcessos) return;
        SincronizarAcessos(manual: false);
    }

    private void AtualizarStatusAcessos()
    {
        var ac = _cfg.Acessos;
        string texto;
        if (!BotThex.Core.Acessos.UnifiCredencial.Configurado) texto = "UniFi não configurado — clique em Configurar para informar o endereço do UDM e a API key.";
        else if (_sincronizandoAcessos) texto = "Sincronizando: baixando Hóspedes na Casa do THEx e atualizando os vouchers…";
        else
        {
            texto = ac.Ativo ? $"Sincronização automática a cada {ac.IntervaloMinutos} min" : "Sincronização automática desligada (use Sincronizar agora)";
            if (_ultimaSyncAcessos is { } u) texto += $" · última {u:dd/MM HH:mm}: {_ultimoResultadoAcessos}";
            if (ac.Ativo) texto += $" · próxima {_proximaSyncAcessos:HH:mm}";
        }
        _form.Acessos.DefinirStatus(texto, _sincronizandoAcessos);
        _form.Sincronizacao.DefinirStatus(texto, _sincronizandoAcessos);
    }

    /// <summary>Registro dos acessos: aparece no painel de Acessos e na tela de Sincronização.</summary>
    private void LogAcessos(string linha)
    {
        _form.Acessos.AdicionarLog(linha);
        _form.Sincronizacao.AdicionarLog(linha);
    }

    /// <summary>Sincronização manual com o PDF do Hóspedes na Casa (tela Sincronização). Não roda junto com a automática.</summary>
    private async Task<BotThex.Core.Acessos.ResultadoSync> SincronizarPdfAsync(BotThex.Core.Acessos.AcessosServico.PreviaPdf previa)
    {
        if (_sincronizandoAcessos) throw new InvalidOperationException("Já tem uma sincronização em andamento. Espere terminar e aplique de novo.");
        _sincronizandoAcessos = true;
        AtualizarStatusAcessos();
        try
        {
            var servico = new BotThex.Core.Acessos.AcessosServico(_cfg, LogAcessos);
            var r = await Task.Run(() => servico.SincronizarPdfAsync(previa, DateTime.Now));
            _ultimaSyncAcessos = DateTime.Now;
            _ultimoResultadoAcessos = $"PDF manual — {r}";
            return r;
        }
        catch (Exception ex)
        {
            try { new BotThex.Core.Acessos.AcessosServico(_cfg).RegistrarFalhaSincronizacao($"PDF manual: {ex.Message}"); } catch { }
            throw;
        }
        finally
        {
            _sincronizandoAcessos = false;
            AtualizarStatusAcessos();
            _form.Acessos.Recarregar();
        }
    }

    private async void SincronizarAcessos(bool manual)
    {
        if (!BotThex.Core.Acessos.UnifiCredencial.Configurado) { if (manual) ConfigurarAcessos(); return; }
        if (manual && Ocupado()) return;
        if (_sincronizandoAcessos) return;
        _sincronizandoAcessos = true;
        _proximaSyncAcessos = DateTime.Now.AddMinutes(Math.Max(10, _cfg.Acessos.IntervaloMinutos));
        if (manual) MostrarJanela(ProgressForm.Pagina.Sincronizacao);
        AtualizarStatusAcessos();
        try
        {
            _ctsAcessos = new CancellationTokenSource();
            var ct = _ctsAcessos.Token;
            var snap = await Task.Run(() => _acessosRunner.ExecutarAsync(new OpcoesExecucao(DateOnly.FromDateTime(DateTime.Today), ["hospedes-casa"], false), ct));
            var job = snap.Jobs.FirstOrDefault();
            if (job?.Estado == EstadoJob.Realizado) _ultimoResultadoAcessos = job.Detalhe;
            else
            {
                _ultimoResultadoAcessos = "não consegui baixar Hóspedes na Casa" + (job is null ? "" : $" ({job.Detalhe})");
                // Mesmo sem o relatório, quem já passou da partida perde o acesso no dia certo
                var servico = new BotThex.Core.Acessos.AcessosServico(_cfg, l => LogAcessos(l));
                try { servico.RegistrarFalhaSincronizacao(_ultimoResultadoAcessos); } catch { }
                var r = await Task.Run(() => servico.RemoverVencidosAsync(DateTime.Now));
                if (r.Removidos > 0) LogAcessos($"Acessos: {r.Removidos} voucher(s) vencido(s) removido(s) mesmo sem o relatório.");
                _icon.ShowBalloonTip(6000, "Robô THEx — acessos ao Wi-Fi", "Não consegui atualizar os vouchers: " + _ultimoResultadoAcessos +
                    "\nSe continuar, use Acessos > Sincronização > Manual (PDF).", ToolTipIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            _ultimoResultadoAcessos = $"erro: {ex.Message}";
            LogAcessos($"Acessos: {ex.Message}");
            try { new BotThex.Core.Acessos.AcessosServico(_cfg).RegistrarFalhaSincronizacao(ex.Message); } catch { }
        }
        finally
        {
            _ultimaSyncAcessos = DateTime.Now;
            _sincronizandoAcessos = false;
            AtualizarStatusAcessos();
            _form.Acessos.Recarregar();
        }
        ColetarConexoes();
    }

    private async void ColetarConexoes()
    {
        if (_coletando || !BotThex.Core.Acessos.UnifiCredencial.Configurado) return;
        _coletando = true;
        try
        {
            var servico = new BotThex.Core.Acessos.AcessosServico(_cfg);
            await Task.Run(() => servico.ColetarConexoesAsync());
            if (_form.Visible && _form.PaginaAtual == ProgressForm.Pagina.Acessos) _form.Acessos.Recarregar();
        }
        catch (Exception ex) { LogAcessos($"Conexões: erro ao consultar o UniFi — {ex.Message}"); }
        finally { _coletando = false; }
    }

    private void ConfigurarAcessos()
    {
        using var f = new UnifiForm(_cfg);
        if (f.ShowDialog() != DialogResult.OK) return;
        _proximaSyncAcessos = DateTime.Now.AddMinutes(1);
        LogAcessos(BotThex.Core.Acessos.UnifiCredencial.Configurado
            ? $"Configuração salva. Sincronização automática {(_cfg.Acessos.Ativo ? $"ligada (a cada {_cfg.Acessos.IntervaloMinutos} min)" : "desligada")}."
            : "UniFi removido deste computador.");
        AtualizarStatusAcessos();
        _form.Acessos.Recarregar();
    }

    // ---------- Ícone ----------

    private enum EstadoIcone { Parado, Executando, Ok, Erro }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    private void AtualizarIcone(EstadoIcone estado, string tooltip)
    {
        Color? cor = estado switch
        {
            EstadoIcone.Executando => Color.FromArgb(37, 99, 235),
            EstadoIcone.Ok => Color.FromArgb(22, 163, 74),
            EstadoIcone.Erro => Color.FromArgb(220, 38, 38),
            _ => null,
        };
        using var bmp = Visual.ComEstado(cor, SystemInformation.SmallIconSize.Width >= 20 ? 32 : 16);
        var hicon = bmp.GetHicon();
        var novo = Icon.FromHandle(hicon);
        _icon.Icon = novo;
        _form.Icon = Visual.Robo;
        if (_iconeAtual is not null) { var antigo = _iconeAtual.Handle; _iconeAtual.Dispose(); DestroyIcon(antigo); }
        _iconeAtual = novo;
        _icon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
    }
}
