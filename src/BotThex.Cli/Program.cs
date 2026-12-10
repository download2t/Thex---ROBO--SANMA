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
        if (args.Length >= 2)
        {
            var so = args[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var r in cfg.Relatorios) r.Ativo = so.Contains(r.Id, StringComparer.OrdinalIgnoreCase);
        }
        var runner = new BotRunner(cfg);
        runner.Log += Console.WriteLine;
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        var snap = await runner.ExecutarAsync(ct: cts.Token);
        return snap.Falhas == 0 ? 0 : 1;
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
        var pend = envio.ListarPendentes().ToList();
        Console.WriteLine($"{pend.Count} arquivo(s) pendente(s).");
        var (ok, rej, fal) = await envio.EnviarPendentesAsync();
        Console.WriteLine($"Enviados: {ok} · recusados: {rej} · ainda pendentes: {fal}");
        return rej + fal == 0 ? 0 : 1;
    }

    case "envio-remover":
        BotThex.Core.Envio.WebSanmaCredencial.Delete();
        Console.WriteLine("Configuração de envio removida.");
        return 0;

    default:
        Console.WriteLine("""
            BotThex CLI
              parse <relatorio> <arquivo> [saida.json]   Lê um arquivo exportado e mostra o JSON
              run                                        Executa todos os relatórios ativos (como a bandeja)
              credenciais                                Grava usuário/senha do THEx no Windows
              envio-config                               Grava endereço + chave da API do WebSanma no Windows
              envio-testar                               Testa endereço + chave (GET …/ping)
              enviar                                     Envia os JSONs pendentes dos últimos dias
              envio-remover                              Remove a configuração de envio
            """);
        return 1;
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
