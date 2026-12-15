using System.Text.Json;

namespace BotThex.Core.Config;

public sealed class BotConfig
{
    /// <summary>"Thex" = navega no THEx com Playwright; "PastaLocal" = pega arquivos já exportados em PastaLocal (testes).</summary>
    public string Fonte { get; set; } = "PastaLocal";
    /// <summary>Página inicial: Dashboard do PMS (sem sessão, redireciona para o login TOTVS Identity).</summary>
    public string ThexUrl { get; set; } = "https://gestaopms.totvshospitalidade.com/dashboard";
    /// <summary>PMS SaaS (THEx), onde ficam os relatórios.</summary>
    public string PmsUrl { get; set; } = "https://gestaopms.totvshospitalidade.com";
    /// <summary>Evita bloquear o usuário do robô por senha errada repetida.</summary>
    public int MaxTentativasLoginPorExecucao { get; set; } = 2;
    public bool Headless { get; set; }
    public string NavegadorCanal { get; set; } = "msedge";

    public string PastaLocal { get; set; } = @"D:\tmp\thex";
    public string PastaTrabalho { get; set; } = @"D:\tmp\thex\work";

    /// <summary>Liga/desliga a execução diária automática da bandeja (manual continua disponível).</summary>
    public bool ModoAutomatico { get; set; } = true;
    public string HorarioExecucao { get; set; } = "06:00";
    public int DiasAtras { get; set; } = 1;
    public int TentativasPorRelatorio { get; set; } = 3;
    public int EsperaEntreTentativasSeg { get; set; } = 10;
    public int RodadasExtrasNoFimDaFila { get; set; } = 1;
    public int TimeoutPassoSeg { get; set; } = 60;
    public int DiasManterLogs { get; set; } = 7;
    // ---- Envio ao WebSanma (endereço e chave ficam no Gerenciador de Credenciais) ----
    /// <summary>Desliga o envio sem apagar a configuração (os JSONs continuam sendo gravados no PC).</summary>
    public bool EnviarAoWebSanma { get; set; } = true;
    public int TimeoutEnvioSeg { get; set; } = 60;
    public int TentativasEnvio { get; set; } = 3;
    public int EsperaEntreEnviosSeg { get; set; } = 10;
    /// <summary>Reenvia JSONs pendentes (WebSanma fora do ar) dos últimos N dias.</summary>
    public int DiasReenvioPendentes { get; set; } = 7;

    /// <summary>SÓ PARA TESTES: guarda os arquivos baixados em work\brutos em vez de apagar (têm dados de hóspedes).</summary>
    public bool ManterArquivosBaixados { get; set; }
    public string PastaBrutos => Path.Combine(PastaTrabalho, "brutos");

    public List<ReportDefinition> Relatorios { get; set; } = new();
    public AcessosConfig Acessos { get; set; } = new();

    /// <summary>Relatórios que vão para o WebSanma (os de Acessos rodam pela parte de Acessos).</summary>
    public IEnumerable<ReportDefinition> RelatoriosWebSanma => Relatorios.Where(r => !r.ParaAcessos);

    public bool UsaThex => string.Equals(Fonte, "Thex", StringComparison.OrdinalIgnoreCase);
    public string PastaDownloads => Path.Combine(PastaTrabalho, "downloads");
    public string PastaSaida => Path.Combine(PastaTrabalho, "saida");
    public string PastaLogs => Path.Combine(PastaTrabalho, "logs");

    public TimeOnly Horario => TimeOnly.TryParse(HorarioExecucao, out var t) ? t : new TimeOnly(6, 0);

    /// <summary>Arquivo onde a bandeja grava o que o usuário muda (sobrepõe o appsettings.json; atualizar o programa não apaga).</summary>
    public static string ArquivoLocal => Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json");

    /// <summary>Grava as configurações editáveis pela bandeja no appsettings.Local.json, mantendo as outras chaves dele.</summary>
    public void SalvarPreferencias()
    {
        var parse = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var raiz = File.Exists(ArquivoLocal)
            ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ArquivoLocal), null, parse)!.AsObject()
            : new System.Text.Json.Nodes.JsonObject();
        raiz["ModoAutomatico"] = ModoAutomatico;
        raiz["HorarioExecucao"] = Horario.ToString("HH:mm");
        raiz["DiasAtras"] = DiasAtras;
        raiz["EnviarAoWebSanma"] = EnviarAoWebSanma;
        raiz["TentativasPorRelatorio"] = TentativasPorRelatorio;
        raiz["Relatorios"] = JsonSerializer.SerializeToNode(Relatorios);
        raiz["Acessos"] = JsonSerializer.SerializeToNode(Acessos);
        var tmp = ArquivoLocal + ".tmp";
        File.WriteAllText(tmp, raiz.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        File.Move(tmp, ArquivoLocal, overwrite: true);
    }

    public static BotConfig Load(string? path = null)
    {
        path ??= Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var docOpts = new System.Text.Json.Nodes.JsonNodeOptions { PropertyNameCaseInsensitive = true };
        var parse = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var raiz = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path), docOpts, parse)!.AsObject();

        // Override local opcional (não versionado): só as chaves presentes substituem as do appsettings.json
        // (o instalador grava aqui as pastas do computador; atualizar o programa não apaga)
        var local = Path.Combine(Path.GetDirectoryName(path)!, "appsettings.Local.json");
        var baseRelatorios = raiz["Relatorios"]?.Deserialize<List<ReportDefinition>>(opts) ?? new();
        var baseAcessos = raiz["Acessos"]?.DeepClone();
        if (File.Exists(local))
            foreach (var (k, v) in System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(local), docOpts, parse)!.AsObject().ToList())
                raiz[k] = v?.DeepClone();

        var cfg = raiz.Deserialize<BotConfig>(opts) ?? new BotConfig();
        // Relatórios: a lista vem sempre do appsettings.json (versão nova do programa traz relatórios novos);
        // do Local só vale o que o usuário escolheu (Ativo) para os que já existiam.
        var escolhas = cfg.Relatorios.ToDictionary(r => r.Id, r => r.Ativo, StringComparer.OrdinalIgnoreCase);
        foreach (var r in baseRelatorios)
            if (escolhas.TryGetValue(r.Id, out var ativo)) r.Ativo = ativo;
        cfg.Relatorios = baseRelatorios;
        // Acessos: chaves novas do appsettings.json completam as do Local
        if (baseAcessos is System.Text.Json.Nodes.JsonObject ba && raiz["Acessos"] is System.Text.Json.Nodes.JsonObject la && !ReferenceEquals(ba, la))
        {
            foreach (var (k, v) in la.ToList()) ba[k] = v?.DeepClone();
            cfg.Acessos = ba.Deserialize<AcessosConfig>(opts) ?? new();
        }
        // Permite %LOCALAPPDATA% etc. nas pastas
        cfg.PastaTrabalho = Environment.ExpandEnvironmentVariables(cfg.PastaTrabalho);
        cfg.PastaLocal = Environment.ExpandEnvironmentVariables(cfg.PastaLocal);

        foreach (var d in new[] { cfg.PastaTrabalho, cfg.PastaDownloads, cfg.PastaSaida, cfg.PastaLogs })
            Directory.CreateDirectory(d);
        return cfg;
    }
}

public sealed class ReportDefinition
{
    public string Id { get; set; } = "";
    public string Nome { get; set; } = "";
    /// <summary>Trecho do nome do arquivo usado no modo PastaLocal.</summary>
    public string ArquivoPadrao { get; set; } = "";
    public List<string> Setores { get; set; } = new();
    public bool Ativo { get; set; } = true;
    /// <summary>False para relatórios "foto do momento" (ex.: Governança), que não têm data de referência.</summary>
    public bool ValidarData { get; set; } = true;
    /// <summary>"WebSanma" (padrão) ou "Acessos" (Hóspedes na Casa → vouchers do Wi-Fi; não grava JSON nem envia).</summary>
    public string Destino { get; set; } = "WebSanma";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ParaAcessos => string.Equals(Destino, "Acessos", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Acessos ao Wi-Fi (vouchers do hotspot UniFi) de hóspedes e funcionários.</summary>
public sealed class AcessosConfig
{
    /// <summary>Liga a sincronização automática (Hóspedes na Casa → vouchers) a cada IntervaloMinutos.</summary>
    public bool Ativo { get; set; }
    public int IntervaloMinutos { get; set; } = 30;
    /// <summary>Nome do site no UniFi (vazio = o primeiro/único).</summary>
    public string SiteUniFi { get; set; } = "";
    /// <summary>O UDM usa certificado próprio (autoassinado) na rede local.</summary>
    public bool IgnorarCertificado { get; set; } = true;
    /// <summary>Dias a mais na validade do voucher além do dia seguinte à partida (cobre prorrogação; o robô apaga no dia certo).</summary>
    public int FolgaVoucherDias { get; set; } = 3;
    public int ValidadeFuncionarioDias { get; set; } = 365;
    /// <summary>Se o relatório vier com menos que este % dos hóspedes ativos, não remove ninguém por "sumiu do relatório".</summary>
    public int ProtecaoQuedaPercentual { get; set; } = 50;
    public int ColetarConexoesMinutos { get; set; } = 5;
    public int DiasManterHistorico { get; set; } = 365;
    // Impressão dos vouchers (Acessos > Imprimir)
    /// <summary>Nome que sai no topo do voucher impresso.</summary>
    public string NomeHotel { get; set; } = "Sanma Hotel";
    /// <summary>Nome da rede Wi-Fi do hotspot (aparece no voucher). Vazio volta para o padrão SANMA.</summary>
    public string RedeWifi { get => _redeWifi; set => _redeWifi = string.IsNullOrWhiteSpace(value) ? RedePadrao : value.Trim(); }
    private string _redeWifi = RedePadrao;
    public const string RedePadrao = "SANMA";
    /// <summary>"A4" (6 cartões por folha, para recortar) ou "Cupom" (80 mm, um por pessoa — impressora térmica).</summary>
    public string FormatoImpressao { get; set; } = "A4";
    /// <summary>Instruções em português e inglês no voucher.</summary>
    public bool ImprimirEmIngles { get; set; } = true;

    public string Pasta(BotConfig cfg) => Path.Combine(cfg.PastaTrabalho, "acessos");
}
