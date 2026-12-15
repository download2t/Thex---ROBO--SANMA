using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BotThex.Core.Config;

namespace BotThex.Core.Acessos;

/// <summary>Endereço do UDM + API key no Gerenciador de Credenciais do Windows (nunca em arquivo).</summary>
public static class UnifiCredencial
{
    public const string Target = "BotThex:UniFi";
    public static void Save(string url, string apiKey) => CredentialStore.Save(Target, url.Trim().TrimEnd('/'), apiKey.Trim());
    public static (string Url, string ApiKey)? Load() => CredentialStore.Load(Target) is { } c ? (c.Usuario, c.Senha) : null;
    public static bool Configurado => Load() is not null;
    public static void Delete() => CredentialStore.Delete(Target);
}

public sealed record UnifiVoucher(string Id, string Codigo, string Nome, DateTime? CriadoEm, DateTime? ActivadoEm, DateTime? ExpiraEm,
    bool Expirado, int? MinutosValidade, int? Usos)
{
    /// <summary>Código como o hóspede digita no portal: 12345-67890.</summary>
    public string CodigoFormatado => Codigo.Length == 10 && Codigo.All(char.IsDigit) ? $"{Codigo[..5]}-{Codigo[5..]}" : Codigo;
}

public sealed record UnifiCliente(string Id, string Nome, string Mac, string Ip, DateTime? ConectadoDesde, bool Convidado, bool Autorizado, string? VoucherId, string? VoucherCodigo);

/// <summary>
/// API oficial do UniFi Network (Integration API, rede local): https://&lt;udm&gt;/proxy/network/integration/v1, cabeçalho X-API-KEY.
/// Hotspot: vouchers (criar / listar / apagar) e clientes (listar / desautorizar convidado).
/// </summary>
public sealed class UnifiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _site;
    private string? _siteId;
    private string? _siteRef;

    public UnifiClient(string url, string apiKey, AcessosConfig cfg)
    {
        var handler = new HttpClientHandler();
        if (cfg.IgnorarCertificado)
        {
            // UDM na rede local usa certificado autoassinado: aceita SÓ para o endereço configurado
            var host = new Uri(url).Host;
            handler.ServerCertificateCustomValidationCallback = (req, _, _, erros) =>
                erros == System.Net.Security.SslPolicyErrors.None || string.Equals(req.RequestUri?.Host, host, StringComparison.OrdinalIgnoreCase);
        }
        _http = new HttpClient(handler) { BaseAddress = new Uri(url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Add("X-API-KEY", apiKey);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        _site = cfg.SiteUniFi;
    }

    public static UnifiClient Criar(AcessosConfig cfg)
    {
        var c = UnifiCredencial.Load() ?? throw new InvalidOperationException("UniFi não configurado (Acessos > Configurar UniFi).");
        return new UnifiClient(c.Url, c.ApiKey, cfg);
    }

    private const string Api = "proxy/network/integration/v1/";

    /// <summary>Confere endereço e chave: lista os sites e devolve o escolhido.</summary>
    public async Task<string> TestarAsync(CancellationToken ct = default)
    {
        await SiteAsync(ct);
        var v = await ListarVouchersAsync(ct);
        return $"Conectado ao site '{_siteRef}' · {v.Count} voucher(s) no hotspot.";
    }

    private async Task<string> SiteAsync(CancellationToken ct)
    {
        if (_siteId is not null) return _siteId;
        var sites = await GetListaAsync(Api + "sites", ct);
        if (sites.Count == 0) throw new InvalidOperationException("Nenhum site encontrado no UniFi.");
        var s = string.IsNullOrWhiteSpace(_site)
            ? sites[0]
            : sites.FirstOrDefault(x => Igual(x?["name"], _site) || Igual(x?["internalReference"], _site) || Igual(x?["id"], _site))
              ?? throw new InvalidOperationException($"Site '{_site}' não encontrado no UniFi. Sites: {string.Join(", ", sites.Select(x => x?["name"]?.ToString()))}");
        _siteId = s!["id"]!.ToString();
        _siteRef = s["internalReference"]?.ToString() ?? s["name"]?.ToString() ?? "default";
        return _siteId;
    }

    public async Task<List<UnifiVoucher>> ListarVouchersAsync(CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        return (await GetListaAsync($"{Api}sites/{site}/hotspot/vouchers", ct)).Select(Voucher).ToList();
    }

    /// <summary>Cria 1 voucher sem limite de dispositivos. A validade (minutos) conta a partir do 1º uso.</summary>
    public async Task<UnifiVoucher> CriarVoucherAsync(string nome, int minutosValidade, CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var corpo = new JsonObject
        {
            ["count"] = 1,
            ["name"] = nome.Length > 60 ? nome[..60] : nome,
            ["timeLimitMinutes"] = Math.Clamp(minutosValidade, 1, 1_000_000),
        };
        using var resp = await _http.PostAsJsonAsync($"{Api}sites/{site}/hotspot/vouchers", corpo, ct);
        var json = await LerAsync(resp, ct);
        var lista = json is JsonArray a ? a : (json?["vouchers"] ?? json?["data"]) as JsonArray;
        var v = lista?.FirstOrDefault() ?? (json?["code"] is not null ? json : null)
            ?? throw new InvalidOperationException("UniFi não devolveu o voucher criado.");
        return Voucher(v);
    }

    public async Task ApagarVoucherAsync(string voucherId, CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        using var resp = await _http.DeleteAsync($"{Api}sites/{site}/hotspot/vouchers/{voucherId}", ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return; // já não existe
        await LerAsync(resp, ct);
    }

    public async Task<List<UnifiCliente>> ListarClientesAsync(CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var clientes = (await GetListaAsync($"{Api}sites/{site}/clients", ct)).Select(Cliente).ToList();

        // A Integration API não diz qual voucher o convidado usou: completa pela API do controlador (stat/guest), se a chave tiver acesso
        if (clientes.Any(c => c.Convidado && c.VoucherCodigo is null))
        {
            var porMac = await AutorizacoesPorMacAsync(ct);
            clientes = clientes.Select(c => c.VoucherCodigo is null && porMac.TryGetValue(c.Mac.ToLowerInvariant(), out var v)
                ? c with { VoucherId = v.Id ?? c.VoucherId, VoucherCodigo = v.Codigo } : c).ToList();
        }
        return clientes;
    }

    /// <summary>Convidados autorizados nas últimas 24h → voucher usado (API "clássica" do UniFi Network).</summary>
    public async Task<Dictionary<string, (string? Id, string Codigo)>> AutorizacoesPorMacAsync(CancellationToken ct = default)
    {
        await SiteAsync(ct);
        var r = new Dictionary<string, (string?, string)>();
        try
        {
            using var resp = await _http.GetAsync($"proxy/network/api/s/{_siteRef}/stat/guest?within=24", ct);
            if (!resp.IsSuccessStatusCode) return r;
            var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
            foreach (var g in (json?["data"] as JsonArray) ?? new JsonArray())
            {
                var mac = g?["mac"]?.ToString();
                var cod = g?["voucher_code"]?.ToString();
                if (mac is null || string.IsNullOrEmpty(cod)) continue;
                r[mac.ToLowerInvariant()] = (g?["voucher_id"]?.ToString(), cod);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException) { }
        return r;
    }

    public async Task DesautorizarAsync(string clienteId, CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        using var resp = await _http.PostAsJsonAsync($"{Api}sites/{site}/clients/{clienteId}/actions", new { action = "UNAUTHORIZE_GUEST_ACCESS" }, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return;
        await LerAsync(resp, ct);
    }

    /// <summary>Para estudar a API desta versão do UniFi: devolve só os NOMES dos campos de cada recurso (sem valores).</summary>
    public async Task<string> SondarAsync(CancellationToken ct = default)
    {
        var site = await SiteAsync(ct);
        var sb = new System.Text.StringBuilder();
        foreach (var (nome, caminho) in new[] { ("sites", Api + "sites"), ("vouchers", $"{Api}sites/{site}/hotspot/vouchers"), ("clients", $"{Api}sites/{site}/clients"), ("stat/guest", $"proxy/network/api/s/{_siteRef}/stat/guest?within=24") })
        {
            try
            {
                using var resp = await _http.GetAsync(caminho, ct);
                var txt = await resp.Content.ReadAsStringAsync(ct);
                var json = JsonNode.Parse(txt);
                var lista = json as JsonArray ?? json?["data"] as JsonArray;
                sb.AppendLine($"{nome}: HTTP {(int)resp.StatusCode} · {lista?.Count ?? 0} item(ns)");
                var campos = (lista ?? new JsonArray()).OfType<JsonObject>().SelectMany(o => Campos(o, "")).Distinct().OrderBy(x => x);
                sb.AppendLine("   " + string.Join(", ", campos));
            }
            catch (Exception ex) { sb.AppendLine($"{nome}: erro {ex.Message}"); }
        }
        return sb.ToString();

        static IEnumerable<string> Campos(JsonObject o, string pre) => o.SelectMany(kv => kv.Value is JsonObject f ? Campos(f, pre + kv.Key + ".") : new[] { pre + kv.Key });
    }

    // ---------------- HTTP ----------------

    private async Task<List<JsonNode?>> GetListaAsync(string caminho, CancellationToken ct)
    {
        var tudo = new List<JsonNode?>();
        for (var offset = 0; ; )
        {
            var sep = caminho.Contains('?') ? '&' : '?';
            using var resp = await _http.GetAsync($"{caminho}{sep}offset={offset}&limit=200", ct);
            var json = await LerAsync(resp, ct);
            var pagina = json as JsonArray ?? json?["data"] as JsonArray ?? new JsonArray();
            tudo.AddRange(pagina);
            var total = json?["totalCount"]?.GetValue<int>();
            offset += pagina.Count;
            if (pagina.Count == 0 || total is null || offset >= total) break;
        }
        return tudo;
    }

    private static async Task<JsonNode?> LerAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        var txt = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var msg = resp.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "API key recusada pelo UniFi",
                HttpStatusCode.NotFound => "endereço não encontrado (a API Integration precisa do UniFi Network 9 ou mais novo)",
                _ => "erro do UniFi",
            };
            string? det = null;
            try { det = JsonNode.Parse(txt)?["message"]?.ToString(); } catch { }
            throw new InvalidOperationException($"{msg} (HTTP {(int)resp.StatusCode}{(det is null ? "" : ": " + det)}).");
        }
        return string.IsNullOrWhiteSpace(txt) ? null : JsonNode.Parse(txt);
    }

    private static bool Igual(JsonNode? n, string s) => string.Equals(n?.ToString(), s, StringComparison.OrdinalIgnoreCase);

    private static DateTime? Data(JsonNode? n) => n is null ? null : DateTime.TryParse(n.ToString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d.ToLocalTime() : null;
    private static int? Int(JsonNode? n) => n is null ? null : int.TryParse(n.ToString(), out var i) ? i : null;

    private static UnifiVoucher Voucher(JsonNode? v) => new(
        v?["id"]?.ToString() ?? "",
        v?["code"]?.ToString() ?? "",
        v?["name"]?.ToString() ?? "",
        Data(v?["createdAt"]), Data(v?["activatedAt"]), Data(v?["expiresAt"]),
        v?["expired"]?.ToString() == "true",
        Int(v?["timeLimitMinutes"]),
        Int(v?["authorizedGuestCount"]));

    private static UnifiCliente Cliente(JsonNode? c)
    {
        var acesso = c?["access"];
        var tipo = acesso?["type"]?.ToString() ?? "";
        var aut = acesso?["authorization"];
        return new UnifiCliente(
            c?["id"]?.ToString() ?? "",
            c?["name"]?.ToString() ?? "",
            c?["macAddress"]?.ToString() ?? "",
            c?["ipAddress"]?.ToString() ?? "",
            Data(c?["connectedAt"]),
            tipo.Equals("GUEST", StringComparison.OrdinalIgnoreCase),
            acesso?["authorized"]?.ToString() == "true",
            aut?["voucherId"]?.ToString() ?? acesso?["voucherId"]?.ToString(),
            aut?["voucherCode"]?.ToString() ?? acesso?["voucherCode"]?.ToString());
    }

    public void Dispose() => _http.Dispose();
}
