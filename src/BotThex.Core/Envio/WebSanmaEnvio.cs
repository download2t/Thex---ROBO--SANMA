using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BotThex.Core.Config;

namespace BotThex.Core.Envio;

/// <summary>Endereço + chave da API do WebSanma, guardados no Gerenciador de Credenciais do Windows.</summary>
public static class WebSanmaCredencial
{
    public const string Target = "BotThex:WebSanma";

    /// <summary>Endereço completo do endpoint, ex.: https://site/api/thex/relatorios</summary>
    public static (string Url, string Chave)? Load() => CredentialStore.Load(Target) is { } c ? (c.Usuario, c.Senha) : null;
    public static void Save(string url, string chave) => CredentialStore.Save(Target, url.Trim().TrimEnd('/'), chave.Trim());
    public static void Delete() => CredentialStore.Delete(Target);
    public static bool Configurado => Load() is { } c && c.Url.Length > 0 && c.Chave.Length > 0;
}

public enum ResultadoEnvio { Enviado, Rejeitado, FalhaTemporaria, NaoConfigurado }

public sealed record RespostaEnvio(ResultadoEnvio Resultado, int? Http, string Mensagem);

/// <summary>
/// Envia os JSONs gerados para POST {url} com cabeçalho X-Api-Key (ver CONTRATO-DADOS.md).
/// Controle de envio: ao lado de cada {relatorio}.json fica {relatorio}.envio.json com o hash do conteúdo enviado —
/// se o JSON for regravado (reprocessamento), o hash muda e ele volta a ficar pendente.
/// </summary>
public sealed class WebSanmaEnvio(BotConfig cfg, Action<string>? log = null)
{
    private const string SufixoControle = ".envio.json";

    public static HttpClient CriarHttp(int timeoutSeg) => new() { Timeout = TimeSpan.FromSeconds(timeoutSeg) };

    /// <summary>Testa endereço + chave: GET {url}/ping com X-Api-Key → 200 = ok.</summary>
    public static async Task<RespostaEnvio> TestarAsync(string url, string chave, CancellationToken ct = default)
    {
        try
        {
            using var http = CriarHttp(20);
            using var req = new HttpRequestMessage(HttpMethod.Get, url.TrimEnd('/') + "/ping");
            req.Headers.Add("X-Api-Key", chave);
            using var resp = await http.SendAsync(req, ct);
            var corpo = await LerResumoAsync(resp, ct);
            return resp.StatusCode switch
            {
                HttpStatusCode.OK => new(ResultadoEnvio.Enviado, 200, "Conexão OK — endereço e chave aceitos."),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new(ResultadoEnvio.Rejeitado, (int)resp.StatusCode, "Chave recusada pelo WebSanma (401/403)."),
                HttpStatusCode.NotFound => new(ResultadoEnvio.Rejeitado, 404, "Endereço não encontrado (404). Confira a URL da API."),
                _ => new(ResultadoEnvio.FalhaTemporaria, (int)resp.StatusCode, $"WebSanma respondeu {(int)resp.StatusCode}. {corpo}".Trim()),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException)
        {
            return new(ResultadoEnvio.FalhaTemporaria, null, $"Sem conexão com o WebSanma: {ex.Message}");
        }
    }

    /// <summary>Envia um JSON (envelope). Tenta até TentativasEnvio vezes em falha temporária.</summary>
    public async Task<RespostaEnvio> EnviarArquivoAsync(string jsonPath, CancellationToken ct = default, int? tentativas = null)
    {
        if (WebSanmaCredencial.Load() is not { } cred || cred.Url.Length == 0)
            return new(ResultadoEnvio.NaoConfigurado, null, "Envio ao WebSanma não configurado.");

        var conteudo = await File.ReadAllTextAsync(jsonPath, ct);
        RespostaEnvio r = new(ResultadoEnvio.FalhaTemporaria, null, "");
        using var http = CriarHttp(cfg.TimeoutEnvioSeg);
        var max = Math.Max(1, tentativas ?? cfg.TentativasEnvio);
        for (var t = 1; t <= max; t++)
        {
            r = await PostAsync(http, cred.Url, cred.Chave, conteudo, ct);
            if (r.Resultado != ResultadoEnvio.FalhaTemporaria) break;
            if (t < max)
            {
                log?.Invoke($"Envio falhou ({r.Mensagem}) — nova tentativa em {cfg.EsperaEntreEnviosSeg}s ({t}/{max})");
                await Task.Delay(TimeSpan.FromSeconds(cfg.EsperaEntreEnviosSeg), ct);
            }
        }
        GravarControle(jsonPath, conteudo, r, cred.Url);
        return r;
    }

    private static async Task<RespostaEnvio> PostAsync(HttpClient http, string url, string chave, string json, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Api-Key", chave);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("BotThex", "1.0"));
            using var resp = await http.SendAsync(req, ct);
            var corpo = await LerResumoAsync(resp, ct);
            var code = (int)resp.StatusCode;
            if (resp.IsSuccessStatusCode) return new(ResultadoEnvio.Enviado, code, "Enviado.");
            // 400/422 = dado inválido → não adianta repetir; 401/403 = chave errada → também não
            if (code is 400 or 401 or 403 or 404 or 413 or 422)
                return new(ResultadoEnvio.Rejeitado, code, $"Recusado pelo WebSanma ({code}). {corpo}".Trim());
            return new(ResultadoEnvio.FalhaTemporaria, code, $"WebSanma respondeu {code}. {corpo}".Trim());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new(ResultadoEnvio.FalhaTemporaria, null, ex is TaskCanceledException ? "Tempo esgotado." : $"Sem conexão: {ex.Message}");
        }
    }

    private static async Task<string> LerResumoAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var s = await resp.Content.ReadAsStringAsync(ct);
            s = s.Replace('\n', ' ').Replace('\r', ' ').Trim();
            return s.Length > 200 ? s[..200] + "…" : s;
        }
        catch { return ""; }
    }

    // ---------------- Controle de pendentes ----------------

    private sealed record Controle(string Estado, string Hash, DateTime Em, int? Http, string Mensagem, string? Url = null);

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];

    private static string CaminhoControle(string jsonPath) => Path.ChangeExtension(jsonPath, null) + SufixoControle;

    private static void GravarControle(string jsonPath, string conteudo, RespostaEnvio r, string url)
    {
        if (r.Resultado is ResultadoEnvio.NaoConfigurado) return;
        // 401/403/404 = chave ou endereço errados (configuração), não o dado: continua pendente para reenviar após corrigir
        var estado = r.Resultado switch
        {
            ResultadoEnvio.Enviado => "enviado",
            ResultadoEnvio.Rejeitado when r.Http is not (401 or 403 or 404) => "rejeitado",
            _ => "pendente",
        };
        try { File.WriteAllText(CaminhoControle(jsonPath), JsonSerializer.Serialize(new Controle(estado, Hash(conteudo), DateTime.Now, r.Http, r.Mensagem, url))); }
        catch { }
    }

    /// <summary>JSON ainda não enviado (ou alterado depois do envio). Rejeitados não voltam a ser enviados.</summary>
    public static bool Pendente(string jsonPath)
    {
        var ctl = CaminhoControle(jsonPath);
        if (!File.Exists(ctl)) return true;
        try
        {
            var c = JsonSerializer.Deserialize<Controle>(File.ReadAllText(ctl));
            if (c is null) return true;
            var mudou = c.Hash != Hash(File.ReadAllText(jsonPath));
            // Trocou o endereço (ex.: de teste para produção) → envia de novo para o novo destino
            var outroDestino = !string.Equals(c.Url, WebSanmaCredencial.Load()?.Url, StringComparison.OrdinalIgnoreCase);
            return mudou || outroDestino || c.Estado == "pendente";
        }
        catch { return true; }
    }

    /// <summary>Todos os JSONs pendentes dos últimos N dias (pasta saida\aaaa-mm-dd\*.json).</summary>
    public IEnumerable<string> ListarPendentes()
    {
        if (!Directory.Exists(cfg.PastaSaida)) yield break;
        var limite = DateTime.Today.AddDays(-cfg.DiasReenvioPendentes);
        foreach (var dir in Directory.GetDirectories(cfg.PastaSaida).OrderBy(d => d))
        {
            if (!DateTime.TryParseExact(Path.GetFileName(dir), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var dia) || dia < limite)
                continue;
            foreach (var f in Directory.GetFiles(dir, "*.json").Where(f => !f.EndsWith(SufixoControle)).OrderBy(f => f))
                if (Pendente(f)) yield return f;
        }
    }

    /// <summary>JSONs gravados de uma data (todos ou só os relatórios pedidos), já enviados ou não.</summary>
    public IEnumerable<string> ListarDaData(DateOnly data, IReadOnlyCollection<string>? relatorios = null)
    {
        var dir = Path.Combine(cfg.PastaSaida, data.ToString("yyyy-MM-dd"));
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.json").Where(f => !f.EndsWith(SufixoControle))
            .Where(f => relatorios is null || relatorios.Contains(Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase))
            .OrderBy(f => f).ToList();
    }

    /// <summary>Envia tudo que está pendente. Devolve (enviados, rejeitados, falhas).</summary>
    public Task<(int Enviados, int Rejeitados, int Falhas)> EnviarPendentesAsync(CancellationToken ct = default)
        => EnviarListaAsync(ListarPendentes().ToList(), ct);

    /// <summary>Envia os arquivos indicados (manual: reenvia mesmo os que já foram). Devolve (enviados, rejeitados, falhas).</summary>
    public async Task<(int Enviados, int Rejeitados, int Falhas)> EnviarListaAsync(IReadOnlyList<string> lista, CancellationToken ct = default)
    {
        int ok = 0, rej = 0, fal = 0;
        for (var i = 0; i < lista.Count; i++)
        {
            var f = lista[i];
            ct.ThrowIfCancellationRequested();
            var nome = $"{Path.GetFileName(Path.GetDirectoryName(f))}/{Path.GetFileNameWithoutExtension(f)}";
            var r = await EnviarArquivoAsync(f, ct);
            switch (r.Resultado)
            {
                case ResultadoEnvio.Enviado: ok++; log?.Invoke($"Enviado ao WebSanma: {nome}"); break;
                case ResultadoEnvio.Rejeitado when r.Http is 401 or 403 or 404:
                    // Chave/endereço errados: todos os outros também seriam recusados → para e deixa pendente
                    log?.Invoke($"Envio interrompido: {r.Mensagem} Corrija em 'Configurar envio ao WebSanma'.");
                    return (ok, rej, fal + (lista.Count - i));
                case ResultadoEnvio.Rejeitado: rej++; log?.Invoke($"RECUSADO pelo WebSanma: {nome} — {r.Mensagem}"); break;
                case ResultadoEnvio.NaoConfigurado: return (ok, rej, fal);
                default: fal++; log?.Invoke($"Envio pendente: {nome} — {r.Mensagem}"); break;
            }
        }
        return (ok, rej, fal);
    }
}
