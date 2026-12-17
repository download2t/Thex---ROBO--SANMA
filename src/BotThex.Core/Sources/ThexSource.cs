using System.Text.RegularExpressions;
using BotThex.Core.Config;
using Microsoft.Playwright;

namespace BotThex.Core.Sources;

/// <summary>Sessão do THEx caiu (voltou para a tela de login). A próxima tentativa refaz o login.</summary>
public sealed class SessaoExpiradaException() : Exception("Sessão do THEx expirou (voltou para o login).");

/// <summary>
/// Navega no THEx como uma pessoa: abre o Edge, faz login (TOTVS Identity) com o usuário do robô e baixa cada relatório.
/// Mapeado em 10/12/2026:
///   Login:  conta.totvshospitalidade.com/auth/login — formulário dentro de iframe (acesso.totvshospitalidade.com)
///   PMS:    gestaopms.totvshospitalidade.com  → /reports (Consultas > Relatórios, aba "Imprimir")
///   Viewer: iframe ebs.totvshospitalidade.com/report/{NOME}?auth=... (DevExpress Web Document Viewer) → Export To > PDF
/// </summary>
public sealed class ThexSource(BotConfig cfg) : IReportSource
{
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IBrowserContext? _context;
    private IPage? _page;
    private bool _logado;
    private int _tentativasLogin;

    public string Nome => "TOTVS THEx";
    public bool ApagarArquivoDepois => true;

    public async Task PrepararAsync(Action<string> etapa, CancellationToken ct)
    {
        if (_browser is null || !_browser.IsConnected)
        {
            etapa("Abrindo navegador");
            await FecharNavegadorAsync();
            // Sem limite, um driver do Playwright travado prendia a execução para sempre (e com ela a trava global do robô).
            var inicio = DateTime.Now;
            try
            {
                _pw = await Playwright.CreateAsync().WaitAsync(LimiteNavegador, ct);
                _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
                {
                    Channel = string.IsNullOrWhiteSpace(cfg.NavegadorCanal) ? null : cfg.NavegadorCanal,
                    Headless = cfg.Headless,
                    Timeout = (float)LimiteNavegador.TotalMilliseconds,
                }).WaitAsync(LimiteNavegador + TimeSpan.FromSeconds(15), ct);
            }
            catch (TimeoutException)
            {
                _browser = null;
                try { _pw?.Dispose(); } catch { }
                _pw = null;
                EncerrarDriversDesde(inicio);
                throw new TimeoutException($"O navegador não abriu em {LimiteNavegador.TotalSeconds:0} s (o driver travou). Fechei o que ficou aberto; a próxima tentativa abre de novo.");
            }
            _context = await _browser.NewContextAsync(new BrowserNewContextOptions
            {
                AcceptDownloads = true,
                Locale = "pt-BR",
                TimezoneId = "America/Sao_Paulo",
                ViewportSize = new ViewportSize { Width = 1440, Height = 900 },
            });
            _context.SetDefaultTimeout(cfg.TimeoutPassoSeg * 1000);
            await ThexNavegacao.BloquearAvisosAsync(_context);
            _logado = false;
        }

        if (_page is null || _page.IsClosed)
        {
            _page = await _context!.NewPageAsync();
            _logado = false;
            await ThexNavegacao.RegistrarRemocaoDeAvisosAsync(_page, etapa);
        }

        if (_logado) return;
        await LoginAsync(etapa);
    }

    private async Task LoginAsync(Action<string> etapa)
    {
        if (_tentativasLogin >= cfg.MaxTentativasLoginPorExecucao)
            throw new InvalidOperationException($"Login já falhou {_tentativasLogin} vez(es) nesta execução — parei para não bloquear o usuário do robô.");
        var cred = CredentialStore.Load()
            ?? throw new InvalidOperationException("Credenciais do THEx não configuradas (menu da bandeja > Configurar acesso).");

        _tentativasLogin++;
        var page = _page!;
        etapa("Abrindo tela de login");
        await page.GotoAsync(cfg.ThexUrl);

        // O formulário fica num iframe do TOTVS Identity: procura o frame que tem o campo de senha
        etapa("Fazendo login no THEx");
        var frame = await AcharFrameAsync(page, "input[type=password]");
        var senha = frame.Locator("input[type=password]:visible").First;
        var usuario = frame.GetByLabel("Usuário", new() { Exact = false });
        if (await usuario.CountAsync() == 0)
            usuario = frame.Locator("input:visible:not([type=password]):not([type=checkbox]):not([type=hidden])");

        await usuario.First.FillAsync(cred.Usuario);
        await senha.FillAsync(cred.Senha);
        await frame.GetByRole(AriaRole.Button, new() { Name = "Entrar", Exact = true }).ClickAsync();

        try
        {
            await page.WaitForURLAsync(u => !u.Contains("/auth/login", StringComparison.OrdinalIgnoreCase),
                new() { Timeout = cfg.TimeoutPassoSeg * 1000 });
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("Login não confirmado: continuou na tela de login (usuário/senha?).");
        }

        // Página inicial é o Dashboard do PMS (se o login cair em "Minha Conta", vai para lá)
        if (!page.Url.StartsWith(cfg.PmsUrl, StringComparison.OrdinalIgnoreCase))
            await page.GotoAsync(cfg.PmsUrl.TrimEnd('/') + "/dashboard");
        etapa("Aguardando Dashboard do PMS");
        await ThexNavegacao.AguardarDashboardAsync(page, cfg);

        _logado = true;
        _tentativasLogin = 0;
        etapa("Login realizado");
    }

    private async Task<IFrame> AcharFrameAsync(IPage page, string seletor)
    {
        var limite = DateTime.UtcNow.AddSeconds(cfg.TimeoutPassoSeg);
        while (DateTime.UtcNow < limite)
        {
            foreach (var f in page.Frames)
            {
                try { if (await f.Locator(seletor).First.IsVisibleAsync()) return f; }
                catch (PlaywrightException) { /* frame recarregando */ }
            }
            await Task.Delay(500);
        }
        throw new TimeoutException($"Campo '{seletor}' não apareceu na tela de login.");
    }

    public async Task<string> BaixarAsync(ReportDefinition relatorio, DateOnly data, Action<string> etapa, CancellationToken ct)
    {
        var page = _page ?? throw new InvalidOperationException("Sessão do THEx não preparada.");
        var navegar = ThexNavegacao.Para(relatorio.Id)
            ?? throw new NotSupportedException($"Navegação do relatório '{relatorio.Nome}' ainda não foi mapeada.");

        var destino = Path.Combine(cfg.PastaDownloads, $"{relatorio.Id}_{data:yyyyMMdd}_{DateTime.Now:HHmmss}");
        try
        {
            return await navegar(new ThexNavegacao.Contexto(page, data, destino, etapa, cfg), ct);
        }
        catch (SessaoExpiradaException)
        {
            _logado = false;
            throw;
        }
    }

    public async Task<string?> RegistrarFalhaAsync(ReportDefinition relatorio, string pastaLogs)
    {
        if (_page is null || _page.IsClosed) return null;
        try
        {
            var path = Path.Combine(pastaLogs, $"falha_{relatorio.Id}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            await _page.ScreenshotAsync(new PageScreenshotOptions { Path = path, FullPage = true });
            return path;
        }
        catch { return null; }
    }

    private static readonly TimeSpan LimiteNavegador = TimeSpan.FromSeconds(60);

    /// <summary>Mata drivers do Playwright (node.exe da pasta .playwright do robô) abertos a partir de "desde" — os desta tentativa que travaram.</summary>
    private static void EncerrarDriversDesde(DateTime desde)
    {
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("node"))
        {
            try
            {
                if (p.StartTime >= desde.AddSeconds(-2) &&
                    p.MainModule?.FileName?.Contains(Path.Combine(AppContext.BaseDirectory, ".playwright"), StringComparison.OrdinalIgnoreCase) == true)
                    p.Kill(entireProcessTree: true);
            }
            catch { /* sem acesso ou já saiu */ }
            finally { p.Dispose(); }
        }
    }

    private async Task FecharNavegadorAsync()
    {
        // Fechar também pode travar se o driver morreu: espera no máximo 15 s por etapa
        try { if (_context is not null) await _context.CloseAsync().WaitAsync(TimeSpan.FromSeconds(15)); } catch { }
        try { if (_browser is not null) await _browser.CloseAsync().WaitAsync(TimeSpan.FromSeconds(15)); } catch { }
        try { _pw?.Dispose(); } catch { }
        _page = null; _context = null; _browser = null; _pw = null;
        _logado = false;
    }

    public ValueTask DisposeAsync() => new(FecharNavegadorAsync());
}

/// <summary>
/// Passo a passo de cada relatório dentro do THEx (menus, filtros, exportar).
/// Cada função recebe a página já logada e devolve o caminho do arquivo baixado.
/// </summary>
public static class ThexNavegacao
{
    public sealed record Contexto(IPage Page, DateOnly Data, string DestinoSemExtensao, Action<string> Etapa, BotConfig Cfg)
    {
        public string Pms(string caminho) => Cfg.PmsUrl.TrimEnd('/') + caminho;
    }

    private static readonly Dictionary<string, Func<Contexto, CancellationToken, Task<string>>> Mapa = new(StringComparer.OrdinalIgnoreCase)
    {
        // ---- Consultas > Relatórios (aba Imprimir) → visualizador DevExpress → PDF ----
        ["rds"] = (c, _) => RelatorioPdfAsync(c, "Resumo Diário de Situação - RDS",
            () => PreencherDataAsync(c, "input[name=Date]", c.Data)),
        ["exercicio-diario"] = (c, _) => RelatorioPdfAsync(c, "Resumo de Exercício Diário",
            () => PreencherDataAsync(c, "input[name=Date]", c.Data)),
        ["estornos-descontos"] = (c, _) => RelatorioPdfAsync(c, "Estornos e Descontos", () => Periodo(c, "StartDate", "EndDate")),
        ["pdvs"] = (c, _) => RelatorioPdfAsync(c, "Borderô", () => Periodo(c, "StartDate", "EndDate")),
        ["analitico-notas"] = (c, _) => RelatorioPdfAsync(c, "Analítico de Notas", () => Periodo(c, "StartDate", "EndDate")),
        ["mudancas-uh"] = (c, _) => RelatorioPdfAsync(c, "Mudança de UH", () => Periodo(c, "InitialDate", "FinalDate")),
        ["governanca"] = (c, _) => RelatorioPdfAsync(c, "Governança", () => Task.CompletedTask),
        // Acessos (Wi-Fi): foto do momento, sem filtro de data
        ["hospedes-casa"] = (c, _) => RelatorioPdfAsync(c, "Hóspedes na Casa", () => Task.CompletedTask),
        // Saldo das Contas na Data — três recortes
        ["contas-avulsas"] = (c, _) => RelatorioPdfAsync(c, "Saldo das Contas", async () =>
        {
            await PreencherDataAsync(c, "input[name=BalanceOnDate]", c.Data);
            c.Etapa("Tipo de Conta = Avulsa");
            await c.Page.Locator("select[name=BillingAccountType]").SelectOptionAsync(new SelectOptionValue { Label = "Avulsa" });
        }),
        ["contas-pendentes"] = (c, _) => RelatorioPdfAsync(c, "Saldo das Contas", async () =>
        {
            await PreencherDataAsync(c, "input[name=BalanceOnDate]", c.Data);
            await LigarSwitchAsync(c, "Somente Conta Pendente");
        }),
        ["contingencia"] = (c, _) => RelatorioPdfAsync(c, "Saldo das Contas", async () =>
        {
            await PreencherDataAsync(c, "input[name=BalanceOnDate]", c.Data);
            await MarcarMultiselectAsync(c, "Status da Reserva", "Check-in");
        }),

        // ---- Listas Interativas → lê a tabela de impressão direto da página (JSON) ----
        ["notas-emitidas"] = (c, _) => ListaInterativaAsync(c, "Notas", "/interactive-report/reports/invoice", () => Task.CompletedTask),
        ["caixa"] = (c, _) => ListaInterativaAsync(c, "Borderô", "/interactive-report/reports/bordereau", async () =>
        {
            c.Etapa("Ligando 'Emite só os pagamentos'");
            var chk = c.Page.Locator("#issuePayment");
            // A "bolinha" (span.ui) tem tamanho zero → clica no próprio checkbox (dispara o change do Angular)
            if (!await chk.IsCheckedAsync()) await chk.EvaluateAsync("e => e.click()");
            await c.Page.WaitForTimeoutAsync(300);
            if (!await chk.IsCheckedAsync()) throw new InvalidOperationException("Não consegui ligar 'Emite só os pagamentos'.");
        }),
    };

    public static Func<Contexto, CancellationToken, Task<string>>? Para(string id) => Mapa.GetValueOrDefault(id);

    // ---------------- Fluxos ----------------

    /// <summary>Relatórios > (nome) > filtros > Filtrar > visualizador > Export To PDF.</summary>
    private static async Task<string> RelatorioPdfAsync(Contexto c, string nomeNoMenu, Func<Task> filtros)
    {
        await AbrirConsultaRelatoriosAsync(c, nomeNoMenu);
        await c.Page.GetByRole(AriaRole.Button, new() { Name = "Filtrar", Exact = true }).WaitForAsync();
        await filtros();
        var viewer = await FiltrarEAbrirVisualizadorAsync(c, "/report/");
        return await ExportarPdfAsync(c, viewer);
    }

    private static async Task Periodo(Contexto c, string nomeInicio, string nomeFim)
    {
        await PreencherDataAsync(c, $"input[name={nomeInicio}]", c.Data);
        await PreencherDataAsync(c, $"input[name={nomeFim}]", c.Data);
    }

    /// <summary>po-switch pelo rótulo: liga se estiver desligado.</summary>
    public static async Task LigarSwitchAsync(Contexto c, string rotulo)
    {
        c.Etapa($"Ligando '{rotulo}'");
        var sw = c.Page.Locator("po-switch").Filter(new() { HasText = rotulo }).Locator("[role=switch]").First;
        if (await sw.GetAttributeAsync("aria-checked") != "true") await sw.ClickAsync();
        if (await sw.GetAttributeAsync("aria-checked") != "true") throw new InvalidOperationException($"Não consegui ligar '{rotulo}'.");
    }

    /// <summary>po-multiselect pelo rótulo: abre e marca o item.</summary>
    public static async Task MarcarMultiselectAsync(Contexto c, string rotulo, string item)
    {
        c.Etapa($"{rotulo} = {item}");
        var ms = c.Page.Locator("po-multiselect").Filter(new() { HasText = rotulo }).First;
        await ms.Locator(".po-multiselect-input, .po-input, input").First.ClickAsync();
        await ms.GetByText(item, new() { Exact = true }).First.ClickAsync();
        await c.Page.Keyboard.PressAsync("Escape");
    }

    /// <summary>
    /// Listas Interativas: escolhe o tipo, preenche o período (dd/MM/yyyy), Consultar e salva as tabelas
    /// de impressão (table.report-container) como JSON — mesmo conteúdo do "Imprimir", sem PDF.
    /// </summary>
    private static async Task<string> ListaInterativaAsync(Contexto c, string tipo, string rota, Func<Task> filtros)
    {
        await AbrirMenuAsync(c, "/interactive-report/reports/all", "Listas Interativas");
        c.Etapa($"Tipo de relatório = {tipo}");
        await c.Page.Locator("select#reportType").SelectOptionAsync(new SelectOptionValue { Label = tipo });
        await c.Page.WaitForURLAsync(u => u.Contains(rota));

        await PreencherPeriodoListaAsync(c);
        await filtros();

        c.Etapa("Consultar");
        var consultar = c.Page.GetByRole(AriaRole.Button, new() { Name = "Consultar", Exact = true });
        // Selecionar o período às vezes já dispara a consulta; senão clica quando habilitar
        for (var i = 0; i < 20 && !await consultar.IsEnabledAsync(); i++) await c.Page.WaitForTimeoutAsync(250);
        if (!await consultar.IsEnabledAsync())
            throw new InvalidOperationException("Botão Consultar continua desabilitado (período não aceito).");
        await consultar.ClickAsync();

        c.Etapa("Aguardando resultado");
        // Resultado = tabela(s) de impressão; dia sem movimento = nenhuma tabela depois de alguns segundos
        try { await c.Page.Locator("table.report-container").First.WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = c.Cfg.TimeoutPassoSeg * 1000 }); }
        catch (TimeoutException)
        {
            // Hotel sempre tem notas e pagamentos no dia: sem tabela = consulta não rodou → falha (tenta de novo, tira print)
            throw new InvalidOperationException("A consulta não retornou nenhuma tabela.");
        }
        await c.Page.WaitForTimeoutAsync(1500); // deixa terminar de renderizar todas as seções

        var json = await c.Page.EvaluateAsync<string>("""
            () => JSON.stringify({
              url: location.pathname,
              filtros: [...document.querySelectorAll('po-datepicker-range input')].map(i => i.value),
              tabelas: [...document.querySelectorAll('table.report-container')].map(t => {
                const limpa = s => (s || '').replace(/\s+/g, ' ').trim();
                const p = t.querySelector('table.printable') || t;
                return {
                  titulo: limpa(t.querySelector('thead.report-header')?.innerText),
                  colunas: [...p.querySelectorAll('thead th')].map(th => limpa(th.innerText)),
                  linhas: [...p.querySelectorAll('tbody tr')].map(tr => [...tr.querySelectorAll('td')].map(td => limpa(td.innerText))),
                  rodape: limpa(t.querySelector('tfoot')?.innerText)
                };
              })
            })
            """);
        var path = c.DestinoSemExtensao + ".json";
        await File.WriteAllTextAsync(path, json);
        c.Etapa($"Tabela salva ({json.Length / 1024} KB)");
        return path;
    }

    /// <summary>
    /// po-datepicker-range das Listas Interativas: sem máscara, exige "dd/MM/yyyy" com barras.
    /// Digitar rápido perde caracteres → digita devagar, confere os dois campos e repete se precisar.
    /// </summary>
    private static async Task PreencherPeriodoListaAsync(Contexto c)
    {
        var alvo = c.Data.ToString("dd/MM/yyyy");
        c.Etapa($"Período {alvo}");
        var ini = c.Page.Locator("po-datepicker-range input[name=start-date]");
        var fim = c.Page.Locator("po-datepicker-range input[name=end-date]");
        await ini.WaitForAsync();

        // 1º caminho: digitação
        for (var tentativa = 1; tentativa <= 2; tentativa++)
        {
            foreach (var campo in new[] { ini, fim })
            {
                // NUNCA usar Backspace aqui: com o campo final vazio, o Backspace "volta" para o campo
                // inicial e apaga a data de lá. Limpa direto pelo valor.
                await campo.FillAsync("");
                await campo.ClickAsync();
                await c.Page.WaitForTimeoutAsync(150);
                await campo.PressSequentiallyAsync(alvo, new() { Delay = 120 });
                await c.Page.WaitForTimeoutAsync(300);
                // Perdeu o último dígito? completa o que falta no mesmo campo
                var v = await campo.InputValueAsync();
                if (v != alvo && v.Length < alvo.Length && alvo.StartsWith(v))
                {
                    await campo.ClickAsync();
                    await campo.PressAsync("End");
                    await campo.PressSequentiallyAsync(alvo[v.Length..], new() { Delay = 150 });
                    await c.Page.WaitForTimeoutAsync(300);
                }
            }
            await c.Page.Keyboard.PressAsync("Tab");
            await c.Page.WaitForTimeoutAsync(500);

            var (vi, vf) = (await ini.InputValueAsync(), await fim.InputValueAsync());
            if (vi == alvo && vf == alvo) return;
            c.Etapa($"Período não aceito ('{vi}' - '{vf}'), tentando de novo ({tentativa}/2)");
        }
        // 2º caminho: calendário (clicar no dia como início e como fim)
        for (var tentativa = 1; tentativa <= 2; tentativa++)
        {
            try
            {
                await EscolherDiaNoCalendarioAsync(c, c.Data);
                await c.Page.WaitForTimeoutAsync(600);
                var (ci, cf) = (await ini.InputValueAsync(), await fim.InputValueAsync());
                if (ci == alvo && cf == alvo) return;
                c.Etapa($"Calendário deixou '{ci}' - '{cf}', tentando de novo");
                await c.Page.Keyboard.PressAsync("Escape");
            }
            catch (Exception ex) when (ex is TimeoutException or PlaywrightException or InvalidOperationException)
            {
                c.Etapa($"Calendário falhou ({ex.Message.Split('\n')[0]})");
                await c.Page.Keyboard.PressAsync("Escape");
            }
        }

        throw new InvalidOperationException($"Período {alvo} não aceito pelo campo de datas.");
    }

    /// <summary>Abre o po-calendar do período, navega até o mês e clica no dia duas vezes (início = fim).</summary>
    private static async Task EscolherDiaNoCalendarioAsync(Contexto c, DateOnly data)
    {
        var pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        string Norm(string s) => BotThex.Core.Pdf.Text.RemoveAccents(Regex.Replace(s, @"\s+", "")).ToLowerInvariant();
        var alvoMes = Norm(data.ToString("MMMM", pt) + data.Year);

        await c.Page.Locator("po-datepicker-range .an-calendar-blank, po-datepicker-range [class*=calendar]").First.ClickAsync(new() { Timeout = 5000 });
        var cal = c.Page.Locator("po-calendar").First;
        await cal.WaitForAsync(new() { Timeout = 5000 });

        for (var clique = 0; clique < 2; clique++)
        {
            ILocator? mes = null;
            for (var nav = 0; nav < 24 && mes is null; nav++)
            {
                var wrappers = cal.Locator(".po-calendar-wrapper");
                var n = await wrappers.CountAsync();
                var titulos = new List<string>();
                for (var i = 0; i < n; i++)
                {
                    var t = Norm(await wrappers.Nth(i).Locator(".po-calendar-header-title").InnerTextAsync(new() { Timeout = 5000 }));
                    titulos.Add(t);
                    if (t == alvoMes) mes = wrappers.Nth(i);
                }
                if (mes is not null) break;
                if (titulos.Count == 0) throw new InvalidOperationException("Calendário sem meses visíveis.");
                // Decide a direção comparando com o 1º mês visível
                var nomes = Enumerable.Range(1, 12).Select(m => Norm(pt.DateTimeFormat.GetMonthName(m))).ToList();
                var m0 = nomes.FindIndex(nm => titulos[0].StartsWith(nm)) + 1;
                var a0 = int.Parse(Regex.Match(titulos[0], @"\d{4}").Value);
                var seta = (data.Year * 12 + data.Month) < (a0 * 12 + m0) ? ".po-calendar-header-left" : ".po-calendar-header-right";
                await cal.Locator(seta).First.ClickAsync(new() { Timeout = 5000 });
                await c.Page.WaitForTimeoutAsync(250);
            }
            if (mes is null) throw new InvalidOperationException($"Mês {alvoMes} não encontrado no calendário.");

            var dia = mes.Locator(".po-calendar-day .po-calendar-box-foreground")
                         .Filter(new() { HasTextRegex = new Regex($"^\\s*{data.Day}\\s*$") }).First;
            await dia.ClickAsync(new() { Timeout = 5000 });
            await c.Page.WaitForTimeoutAsync(400);
        }
    }

    /// <summary>Volta ao Dashboard (inicializa a sessão do PMS) e clica no link do menu.</summary>
    private static async Task AbrirMenuAsync(Contexto c, string href, string nome)
    {
        c.Etapa($"Abrindo {nome}");
        if (!c.Page.Url.StartsWith(c.Pms("/dashboard"), StringComparison.OrdinalIgnoreCase))
        {
            await c.Page.GotoAsync(c.Pms("/dashboard"));
            if (c.Page.Url.Contains("/auth/login", StringComparison.OrdinalIgnoreCase)) throw new SessaoExpiradaException();
            await AguardarDashboardAsync(c.Page, c.Cfg);
        }
        // Logo após o login o menu às vezes ainda não responde: confere se a rota mudou e clica de novo
        var rota = href.TrimEnd('/');
        for (var i = 1; i <= 4; i++)
        {
            await c.Page.EvaluateAsync($"() => {{ const a = document.querySelector('a[href=\"{href}\"]'); if (!a) throw new Error('Link {nome} não encontrado no menu'); a.click(); }}");
            try
            {
                await c.Page.WaitForURLAsync(u => new Uri(u).AbsolutePath.StartsWith(rota.Replace("/all", ""), StringComparison.OrdinalIgnoreCase), new() { Timeout = 8000 });
                return;
            }
            catch (TimeoutException) { c.Etapa($"Menu '{nome}' não abriu, clicando de novo ({i}/4)"); }
        }
        throw new InvalidOperationException($"Menu '{nome}' não abriu.");
    }

    // ---------------- Passos reaproveitáveis ----------------

    /// <summary>Consultas > Relatórios (aba Imprimir) e clica no relatório pelo nome exato.</summary>
    public static async Task AbrirConsultaRelatoriosAsync(Contexto c, string nomeRelatorio, string aba = "Imprimir")
    {
        // Navega pelo link do menu (rota interna do Angular) a partir do Dashboard
        await AbrirMenuAsync(c, "/reports", "Consultas > Relatórios");
        await c.Page.GetByText("Consulta de Relatórios").First.WaitForAsync();
        if (aba != "Imprimir")
            await c.Page.GetByRole(AriaRole.Tab).Filter(new() { HasText = aba }).ClickAsync();

        // Item da lista (li) com o nome exato — evita clicar no título da seção (ex.: "Governança")
        c.Etapa($"Selecionando '{nomeRelatorio}'");
        await c.Page.Locator("li").Filter(new() { HasTextRegex = new Regex($"^\\s*{Regex.Escape(nomeRelatorio)}\\s*$") }).First.ClickAsync();
    }

    /// <summary>
    /// O THEx carrega o GetDemo (app.getdemo.com.br), que abre avisos e tours em iframes por cima de tudo
    /// (ex.: 14/12/2026 "Verificação em duas etapas obrigatória"). Eles bloqueiam os cliques do robô.
    /// 1) o navegador do robô não carrega nada do GetDemo; 2) CSS esconde esses iframes se algum aparecer.
    /// </summary>
    public static readonly Regex DominiosDeAviso = new(@"^https?://([^/]+\.)?getdemo\.com\.br(/|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private const string SeletorAvisos = "iframe[src*='getdemo' i], iframe[getdemo-checklist-player], iframe[getdemo-hotspot-player], iframe[getdemo-banner-player], iframe[getdemo-help-center-player]";

    public static async Task BloquearAvisosAsync(IBrowserContext ctx)
    {
        await ctx.RouteAsync(DominiosDeAviso, r => r.AbortAsync());
        await ctx.AddInitScriptAsync("""
            (() => {
              const css = "SELETOR { display: none !important; pointer-events: none !important; }";
              const por = () => { const s = document.createElement('style'); s.textContent = css; (document.head || document.documentElement).appendChild(s); };
              if (document.documentElement) por(); else document.addEventListener('DOMContentLoaded', por);
            })();
            """.Replace("SELETOR", SeletorAvisos));
    }

    /// <summary>Plano B: se um aviso do GetDemo ficar visível antes de um clique, remove os iframes dele e segue.</summary>
    public static async Task RegistrarRemocaoDeAvisosAsync(IPage page, Action<string> etapa)
    {
        await page.AddLocatorHandlerAsync(page.Locator(SeletorAvisos).First, async () =>
        {
            await page.EvaluateAsync("s => document.querySelectorAll(s).forEach(f => f.remove())", SeletorAvisos);
            etapa("Aviso do THEx (GetDemo) removido da tela");
        });
    }

    /// <summary>Dashboard carregado = "Você está no &lt;HOTEL&gt;" visível.</summary>
    public static async Task AguardarDashboardAsync(IPage page, BotConfig cfg)
    {
        if (page.Url.Contains("/auth/login", StringComparison.OrdinalIgnoreCase)) throw new SessaoExpiradaException();
        await page.GetByText("Você está no").First.WaitForAsync(new() { Timeout = cfg.TimeoutPassoSeg * 1000 });
    }

    /// <summary>Campo de data PO UI (po-datepicker): digita ddMMyyyy e confere o valor.</summary>
    public static async Task PreencherDataAsync(Contexto c, string seletor, DateOnly data)
    {
        c.Etapa($"Preenchendo data {data:dd/MM/yyyy}");
        var campo = c.Page.Locator(seletor).First;
        await campo.WaitForAsync();
        await campo.ClickAsync();
        await campo.FillAsync("");
        await campo.PressSequentiallyAsync(data.ToString("ddMMyyyy"), new() { Delay = 60 });
        await campo.PressAsync("Tab");
        var valor = await campo.InputValueAsync();
        if (valor != data.ToString("dd/MM/yyyy"))
            throw new InvalidOperationException($"Data não aceita pelo campo (ficou '{valor}').");
    }


    /// <summary>
    /// Clica em Filtrar e devolve o frame do visualizador DevExpress (iframe ebs.../report/...).
    /// IMPORTANTE: não sair da página — o PMS grava os filtros no servidor (ReportParameterUId) enquanto o iframe abre.
    /// </summary>
    public static async Task<IFrame> FiltrarEAbrirVisualizadorAsync(Contexto c, string caminhoViewer)
    {
        c.Etapa("Gerando relatório (Filtrar)");
        await c.Page.GetByRole(AriaRole.Button, new() { Name = "Filtrar", Exact = true }).ClickAsync();

        c.Etapa("Abrindo visualizador");
        var limite = DateTime.UtcNow.AddSeconds(c.Cfg.TimeoutPassoSeg);
        IFrame? frame = null;
        while (frame is null && DateTime.UtcNow < limite)
        {
            frame = c.Page.Frames.FirstOrDefault(f => f.Url.Contains(caminhoViewer, StringComparison.OrdinalIgnoreCase));
            if (frame is null) await Task.Delay(500);
        }
        if (frame is null) throw new TimeoutException("Visualizador do relatório não abriu.");
        await AguardarDocumentoProntoAsync(c, frame);
        return frame;
    }

    /// <summary>Espera o DevExpress terminar de montar o documento (progresso oculto e contador "1 of N").</summary>
    public static async Task AguardarDocumentoProntoAsync(Contexto c, IFrame frame)
    {
        c.Etapa("Aguardando relatório carregar");
        var t = c.Cfg.TimeoutPassoSeg * 3000;
        // Espera o documento ficar pronto OU o THEx responder com erro (JSON {"code","message","detailedMessage"}
        // no lugar do visualizador) — nesse caso falha na hora com a mensagem da TOTVS, sem esperar o tempo limite.
        var resultado = await frame.WaitForFunctionAsync("""
            () => {
              const txt = (document.body && document.body.innerText) || '';
              if (/"detailedMessage"\s*:/.test(txt) || /^\s*\{\s*"code"\s*:/.test(txt)) {
                const m = txt.match(/"message"\s*:\s*"([^"]*)"/);
                const d = txt.match(/"detailedMessage"\s*:\s*"([^"]*)"/);
                return 'ERRO|' + [m && m[1], d && d[1]].filter(Boolean).join(' — ');
              }
              if (!document.querySelector("[title='Export To']")) return false;
              const p = document.querySelector('.dxrd-preview-progress');
              const ocupado = p && p.offsetParent !== null;
              const pager = [...document.querySelectorAll('.dx-texteditor-input')].map(e => e.value).find(v => /^\d+ \D+ \d+$/.test(v || ''));
              return !ocupado && pager && !/ 0$/.test(pager) ? 'OK' : false;
            }
            """, null, new() { Timeout = t * 2, PollingInterval = 500 });
        var estado = await resultado.JsonValueAsync<string>();
        if (estado.StartsWith("ERRO|"))
            throw new InvalidOperationException($"O THEx devolveu erro ao gerar o relatório (falha no servidor da TOTVS): {estado[5..]}");
    }

    /// <summary>DevExpress: Export To > PDF, dentro do frame do visualizador.</summary>
    public static async Task<string> ExportarPdfAsync(Contexto c, IFrame frame)
    {
        c.Etapa("Exportando PDF");
        return await CapturarArquivoAsync(c, ".pdf", async () =>
        {
            await frame.Locator("[title='Export To']").First.ClickAsync();
            await frame.Locator(".dxrd-preview-export-item-text").Filter(new() { HasTextRegex = new Regex("^PDF$") }).First.ClickAsync();
        });
    }

    /// <summary>
    /// Executa a ação e espera o arquivo: download em qualquer aba (inclusive aba nova) ou PDF aberto numa aba nova.
    /// Registra no log o que aconteceu (útil para mapear relatórios novos).
    /// </summary>
    public static async Task<string> CapturarArquivoAsync(Contexto c, string extensaoPadrao, Func<Task> acao)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ctx = c.Page.Context;
        var popups = new List<IPage>();
        var downloads = new List<IDownload>();

        void OnDownload(object? s, IDownload d)
        {
            lock (downloads) downloads.Add(d);
            c.Etapa($"Download iniciado ({d.SuggestedFilename})");
            _ = SalvarAsync(d);
        }

        async Task SalvarAsync(IDownload d)
        {
            try
            {
                var ext = Path.GetExtension(d.SuggestedFilename);
                var path = c.DestinoSemExtensao + (string.IsNullOrEmpty(ext) ? extensaoPadrao : ext);
                await d.SaveAsAsync(path);
                tcs.TrySetResult(path);
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }

        void OnResponse(object? s, IResponse r)
        {
            if (!r.Headers.TryGetValue("content-type", out var tipo) || !tipo.Contains("application/pdf")) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var body = await r.BodyAsync();
                    var path = c.DestinoSemExtensao + ".pdf";
                    await File.WriteAllBytesAsync(path, body);
                    tcs.TrySetResult(path);
                }
                catch { /* virou download: o evento de download resolve */ }
            });
        }

        void OnPage(object? s, IPage p)
        {
            lock (popups) popups.Add(p);
            c.Etapa("Exportação abriu uma aba nova");
            p.Download += OnDownload;
            p.Response += OnResponse;
        }

        foreach (var p in ctx.Pages) p.Download += OnDownload;
        ctx.Page += OnPage;
        try
        {
            await acao();
            string path;
            try { path = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(c.Cfg.TimeoutPassoSeg * 2)); }
            catch (TimeoutException) { throw new TimeoutException("O THEx não entregou o arquivo exportado a tempo."); }
            if (new FileInfo(path).Length == 0) throw new InvalidOperationException("Arquivo exportado veio vazio.");
            c.Etapa($"Arquivo recebido ({new FileInfo(path).Length / 1024} KB)");
            return path;
        }
        finally
        {
            ctx.Page -= OnPage;
            foreach (var p in ctx.Pages) p.Download -= OnDownload;
            // Fecha abas extras sem esperar (fechar aba com download pendente pode travar)
            foreach (var p in popups) { p.Response -= OnResponse; p.Download -= OnDownload; _ = FecharSemEsperarAsync(p); }
        }
    }

    private static async Task FecharSemEsperarAsync(IPage p)
    {
        try { if (!p.IsClosed) await p.CloseAsync(new() { RunBeforeUnload = false }).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
    }
}
