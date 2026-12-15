using System.Text;
using BotThex.Core.Config;
using BotThex.Core.Output;
using BotThex.Core.Reports;
using BotThex.Core.Runner;

Console.OutputEncoding = Encoding.UTF8;

switch (args.FirstOrDefault()?.ToLowerInvariant())
{
    case "parse" when args.Length >= 3:
    {
        // botthex parse rds "D:\tmp\thex\RDS.pdf" [saida.json]
        var parser = ReportParsers.Get(args[1]) ?? throw new ArgumentException($"Relatório sem leitor: {args[1]}. Disponíveis: {string.Join(", ", ReportParsers.Ids)}");
        var r = parser.Parse(args[2]);
        var json = JsonOutput.Serialize(r);
        if (args.Length >= 4) { File.WriteAllText(args[3], json); Console.WriteLine($"Gravado em {args[3]}"); }
        else Console.WriteLine(json);
        foreach (var a in r.Avisos) Console.Error.WriteLine($"AVISO: {a}");
        return r.Avisos.Count == 0 ? 0 : 2;
    }

    case "texto" when args.Length >= 2:
    {
        // botthex texto arquivo.pdf [maxLinhas] — linhas do PDF agrupadas por posição (para estudar relatórios novos)
        var max = args.Length >= 3 ? int.Parse(args[2]) : 60;
        var pdf = BotThex.Core.Pdf.PdfLayout.Read(args[1]);
        foreach (var row in BotThex.Core.Pdf.PdfLayout.GroupRows(pdf.Words).Take(max))
            Console.WriteLine($"{row.Top,7:F0} | " + string.Join("  ", row.Words.Select(w => $"{w.Text}@{w.Left:F0}")));
        Console.WriteLine($"... rodapé: {string.Join(" / ", pdf.FooterRows.Select(f => f.Text))}");
        return 0;
    }

    case "run":
    {
        // Mesma execução da bandeja, no console (útil em servidor / Agendador de Tarefas)
        var cfg = BotConfig.Load();
        // run [id1,id2] [--manter] → só esses relatórios / guarda os PDFs em work\brutos (testes)
        if (args.Contains("--manter")) { cfg.ManterArquivosBaixados = true; args = args.Where(a => a != "--manter").ToArray(); }
        var (resto, de, ate, semEnvio) = Opcoes(args);
        IReadOnlyCollection<string>? so = resto.Length >= 2
            ? resto[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : null;
        var runner = new BotRunner(cfg);
        runner.Log += Console.WriteLine;
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        var falhas = 0;
        for (var d = de; d is null || d <= ate; d = d.Value.AddDays(1))
        {
            var snap = await runner.ExecutarAsync(new OpcoesExecucao(d, so, semEnvio ? false : null), cts.Token);
            falhas += snap.Falhas;
            if (d is null) break;
        }
        return falhas == 0 ? 0 : 1;
    }

    case "credenciais":
    {
        Console.Write("Usuário do THEx (robô): ");
        var u = Console.ReadLine() ?? "";
        Console.Write("Senha: ");
        var s = LerSenha();
        CredentialStore.Save(u.Trim(), s);
        Console.WriteLine("Credenciais gravadas no Gerenciador de Credenciais do Windows.");
        return 0;
    }

    case "config":
    {
        // config [--automatico sim|nao] [--horario HH:mm] [--dias N] [--envio auto|manual] [--relatorios id1,id2|todos]
        var cfg = BotConfig.Load();
        var mudou = false;
        for (var i = 1; i + 1 < args.Length; i += 2)
        {
            var v = args[i + 1];
            switch (args[i])
            {
                case "--automatico": cfg.ModoAutomatico = v is "sim" or "s" or "true" or "1"; break;
                case "--horario": cfg.HorarioExecucao = TimeOnly.ParseExact(v, "HH:mm").ToString("HH:mm"); break;
                case "--dias": cfg.DiasAtras = Math.Clamp(int.Parse(v), 0, 30); break;
                case "--envio": cfg.EnviarAoWebSanma = v is "auto" or "automatico"; break;
                case "--relatorios":
                    var ids = v.Split(',', StringSplitOptions.TrimEntries);
                    foreach (var r in cfg.RelatoriosWebSanma.Where(r => ReportParsers.Get(r.Id) is not null))
                        r.Ativo = v == "todos" || ids.Contains(r.Id, StringComparer.OrdinalIgnoreCase);
                    break;
                default: Console.WriteLine($"Opção desconhecida: {args[i]}"); return 1;
            }
            mudou = true;
        }
        if (mudou) { cfg.SalvarPreferencias(); Console.WriteLine($"Gravado em {BotConfig.ArquivoLocal}"); cfg = BotConfig.Load(); }
        Console.WriteLine($"Automático: {(cfg.ModoAutomatico ? "ligado" : "desligado")} · horário {cfg.Horario:HH:mm} · dados de {cfg.DiasAtras} dia(s) antes");
        Console.WriteLine($"Envio ao WebSanma: {(cfg.EnviarAoWebSanma ? "automático" : "manual")} ({(BotThex.Core.Envio.WebSanmaCredencial.Configurado ? "configurado" : "não configurado")})");
        Console.WriteLine($"Relatórios: {string.Join(", ", cfg.RelatoriosWebSanma.Where(r => r.Ativo).Select(r => r.Id))}");
        return 0;
    }

    case "envio-config":
    {
        Console.Write("Endereço da API (https://…/api/thex/relatorios): ");
        var url = (Console.ReadLine() ?? "").Trim();
        Console.Write("Chave da API: ");
        var chave = LerSenha();
        BotThex.Core.Envio.WebSanmaCredencial.Save(url, chave);
        Console.WriteLine("Gravado no Gerenciador de Credenciais do Windows.");
        return 0;
    }

    case "envio-testar":
    {
        if (BotThex.Core.Envio.WebSanmaCredencial.Load() is not { } c) { Console.WriteLine("Envio não configurado (use envio-config)."); return 1; }
        var r = await BotThex.Core.Envio.WebSanmaEnvio.TestarAsync(c.Url, c.Chave);
        Console.WriteLine($"{c.Url}: {r.Mensagem}");
        return r.Resultado == BotThex.Core.Envio.ResultadoEnvio.Enviado ? 0 : 1;
    }

    case "enviar":
    {
        // Envia os JSONs pendentes dos últimos dias (os que ainda não foram aceitos pelo WebSanma)
        var cfg = BotConfig.Load();
        var envio = new BotThex.Core.Envio.WebSanmaEnvio(cfg, Console.WriteLine);
        var (resto, de, ate, _) = Opcoes(args);
        IReadOnlyCollection<string>? so = resto.Length >= 2
            ? resto[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : null;
        // enviar --data dd/MM/aaaa [--ate dd/MM/aaaa] [ids] → reenvia os dados gravados dessas datas; sem --data → só os pendentes
        var lista = de is null
            ? envio.ListarPendentes().ToList()
            : Enumerable.Range(0, ate!.Value.DayNumber - de.Value.DayNumber + 1).SelectMany(i => envio.ListarDaData(de.Value.AddDays(i), so)).ToList();
        Console.WriteLine($"{lista.Count} arquivo(s) para enviar.");
        var (ok, rej, fal) = await envio.EnviarListaAsync(lista);
        Console.WriteLine($"Enviados: {ok} · recusados: {rej} · ainda pendentes: {fal}");
        return rej + fal == 0 ? 0 : 1;
    }

    // ---------------- Acessos (Wi-Fi / UniFi) ----------------

    case "unifi-config":
    {
        Console.Write("Endereço do UDM (ex.: https://192.168.1.1): ");
        var url = (Console.ReadLine() ?? "").Trim();
        Console.Write("API key do UniFi: ");
        var chave = LerSenha();
        BotThex.Core.Acessos.UnifiCredencial.Save(url, chave);
        Console.WriteLine("Gravado no Gerenciador de Credenciais do Windows.");
        return 0;
    }

    case "unifi-testar":
    case "unifi-sondar":
    {
        var cfg = BotConfig.Load();
        using var u = BotThex.Core.Acessos.UnifiClient.Criar(cfg.Acessos);
        Console.WriteLine(args[0] == "unifi-testar" ? await u.TestarAsync() : await u.SondarAsync());
        return 0;
    }

    case "unifi-remover":
        BotThex.Core.Acessos.UnifiCredencial.Delete();
        Console.WriteLine("Configuração do UniFi removida.");
        return 0;

    case "acessos-simular" when args.Length == 1:
    {
        // Baixa Hóspedes na Casa do THEx e mostra o que faria (sem UniFi, sem gravar)
        var cfg = BotConfig.Load();
        var runner = new BotRunner(cfg) { GravarProgresso = false };
        runner.Log += Console.WriteLine;
        var snap = await runner.ExecutarAsync(new OpcoesExecucao(DateOnly.FromDateTime(DateTime.Today), ["hospedes-casa"], false, SimularAcessos: true));
        return snap.Falhas == 0 ? 0 : 1;
    }

    case "acessos-simular" when args.Length >= 2:
    {
        // acessos-simular HospedesNaCasa.pdf → o que a sincronização faria (sem falar com o UniFi, sem gravar)
        var cfg = BotConfig.Load();
        var rel = ReportParsers.Get("hospedes-casa")!.Parse(args[1]);
        var reservas = BotThex.Core.Reports.Especificos.HospedesCasaParser.Reservas(rel);
        var r = await new BotThex.Core.Acessos.AcessosServico(cfg, Console.WriteLine).SincronizarHospedesAsync(reservas, DateTime.Now, simular: true);
        Console.WriteLine($"{reservas.Count} reserva(s), {reservas.Sum(x => x.Hospedes.Count)} hóspede(s) no relatório.");
        Console.WriteLine($"Simulação: {r}");
        foreach (var a in r.Avisos.Concat(rel.Avisos)) Console.WriteLine($"AVISO: {a}");
        return 0;
    }

    case "acessos-sincronizar":
    {
        // Baixa Hóspedes na Casa do THEx e sincroniza os vouchers (o mesmo que a bandeja faz a cada intervalo)
        var cfg = BotConfig.Load();
        var runner = new BotRunner(cfg) { GravarProgresso = false };
        runner.Log += Console.WriteLine;
        var snap = await runner.ExecutarAsync(new OpcoesExecucao(DateOnly.FromDateTime(DateTime.Today), ["hospedes-casa"], false));
        return snap.Falhas == 0 ? 0 : 1;
    }

    case "funcionarios-previa" when args.Length >= 2:
    case "funcionarios-importar" when args.Length >= 2:
    {
        // funcionarios-previa planilha.xlsx → o que seria importado (só contagens) · funcionarios-importar planilha.xlsx [--dias N]
        var cfg = BotConfig.Load();
        var servico = new BotThex.Core.Acessos.AcessosServico(cfg, Console.WriteLine);
        var p = BotThex.Core.Acessos.PlanilhaFuncionarios.Prever(args[1], servico);
        Console.WriteLine("Colunas: " + string.Join(", ", p.Colunas.Select(c => $"{c.Key} = \"{c.Value}\"")));
        foreach (var g in p.Linhas.GroupBy(l => l.Situacao)) Console.WriteLine($"  {g.Key}: {g.Count()}");
        Console.WriteLine($"  Sem CPF: {p.Linhas.Count(l => l.Dados.Documento is null)} · setores: {p.Linhas.Select(l => l.Dados.Setor).Distinct().Count()}");
        if (p.ForaDaPlanilha.Count > 0) Console.WriteLine($"  Com acesso ativo e fora da planilha: {p.ForaDaPlanilha.Count} (desative pelo painel, se for o caso)");
        if (args[0] == "funcionarios-previa") return 0;

        var dias = args.SkipWhile(a => a != "--dias").Skip(1).Select(int.Parse).Cast<int?>().FirstOrDefault();
        int ok = 0, erro = 0;
        foreach (var l in p.Linhas.Where(l => l.Situacao == BotThex.Core.Acessos.SituacaoImportacao.Novo))
        {
            try { await servico.CadastrarFuncionarioAsync(l.Dados, dias, "Funcionário importado da planilha"); ok++; }
            catch (Exception ex) { erro++; Console.WriteLine($"Linha {l.Linha}: {ex.Message}"); }
        }
        Console.WriteLine($"Importados: {ok} · erros: {erro}");
        return erro == 0 ? 0 : 1;
    }

    case "acessos-coletar":
    {
        var cfg = BotConfig.Load();
        var (ok, sem) = await new BotThex.Core.Acessos.AcessosServico(cfg, Console.WriteLine).ColetarConexoesAsync();
        Console.WriteLine($"{ok} dispositivo(s) registrados em vouchers do robô · {sem} convidado(s) sem voucher reconhecido.");
        return 0;
    }

    case "envio-remover":
        BotThex.Core.Envio.WebSanmaCredencial.Delete();
        Console.WriteLine("Configuração de envio removida.");
        return 0;

    default:
        Console.WriteLine("""
            BotThex CLI
              parse <relatorio> <arquivo> [saida.json]   Lê um arquivo exportado e mostra o JSON
              run [ids] [--data dd/MM/aaaa] [--ate dd/MM/aaaa] [--sem-envio]
                                                         Executa (padrão: relatórios ativos, dados de hoje − DiasAtras)
              credenciais                                Grava usuário/senha do THEx no Windows
              config [--automatico sim|nao] [--horario HH:mm] [--dias N] [--envio auto|manual] [--relatorios ids|todos]
                                                         Mostra ou muda as configurações (as mesmas da bandeja)
              envio-config                               Grava endereço + chave da API do WebSanma no Windows
              envio-testar                               Testa endereço + chave (GET …/ping)
              enviar [ids] [--data dd/MM/aaaa] [--ate dd/MM/aaaa]
                                                         Envia os pendentes, ou os dados gravados das datas pedidas
              envio-remover                              Remove a configuração de envio
              unifi-config | unifi-testar | unifi-remover
                                                         Endereço + API key do UDM (Gerenciador de Credenciais) / testa / remove
              unifi-sondar                               Mostra os campos que a API do UniFi devolve (sem valores)
              acessos-simular <HospedesNaCasa.pdf>       O que a sincronização de vouchers faria (não altera nada)
              acessos-sincronizar                        Baixa Hóspedes na Casa e cria/remove vouchers
              acessos-coletar                            Registra os dispositivos conectados em cada voucher
            """);
        return 1;
}

static (string[] Resto, DateOnly? De, DateOnly? Ate, bool SemEnvio) Opcoes(string[] args)
{
    DateOnly? de = null, ate = null;
    var semEnvio = false;
    var resto = new List<string>();
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--data": de = Data(args[++i]); break;
            case "--ate": ate = Data(args[++i]); break;
            case "--sem-envio": semEnvio = true; break;
            default: resto.Add(args[i]); break;
        }
    }
    if (ate is not null && de is null) throw new ArgumentException("--ate precisa de --data.");
    ate ??= de;
    if (de > ate) throw new ArgumentException("--ate antes de --data.");
    return (resto.ToArray(), de, ate, semEnvio);

    static DateOnly Data(string s) => DateOnly.ParseExact(s, ["dd/MM/yyyy", "yyyy-MM-dd"], System.Globalization.CultureInfo.InvariantCulture);
}

static string LerSenha()
{
    var sb = new StringBuilder();
    while (true)
    {
        var k = Console.ReadKey(intercept: true);
        if (k.Key == ConsoleKey.Enter) { Console.WriteLine(); return sb.ToString(); }
        if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
        sb.Append(k.KeyChar);
    }
}
