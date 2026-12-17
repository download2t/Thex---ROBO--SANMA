using System.Text.RegularExpressions;
using BotThex.Core.Config;
using BotThex.Core.Pdf;
using BotThex.Core.Reports.Especificos;

namespace BotThex.Core.Acessos;

public sealed record ResultadoSync(int Criados, int Atualizados, int Removidos, int Erros, List<string> Avisos)
{
    public override string ToString() =>
        $"{Criados} voucher(s) criado(s), {Atualizados} atualizado(s), {Removidos} removido(s)" + (Erros > 0 ? $", {Erros} erro(s)" : "");
}

/// <summary>
/// Regras dos acessos ao Wi-Fi:
///  · Hóspede do relatório "Hóspedes na Casa" sem acesso ativo → cria um voucher (1 por hóspede, sem limite de dispositivos).
///  · O voucher é apagado no dia seguinte à partida (sai dia 16 → apagado dia 17). Se o hóspede sumir do relatório antes
///    (check-out antecipado), vale o dia seguinte ao último dia em que apareceu.
///  · Funcionário: cadastro manual (nome, documento, setor); vale ValidadeFuncionarioDias ou até ser desativado.
///  · Tudo fica registrado (quem, reserva, voucher, dispositivos e horários) para identificar cada usuário da rede.
/// </summary>
public sealed class AcessosServico(BotConfig cfg, Action<string>? log = null, Func<UnifiClient>? unifiFactory = null)
{
    private readonly AcessosConfig _ac = cfg.Acessos;
    /// <summary>UniFi configurado no Windows (ou outro, nos testes).</summary>
    private UnifiClient NovoUnifi() => unifiFactory?.Invoke() ?? UnifiClient.Criar(_ac);
    public AcessosDb Db { get; } = new(cfg.Acessos.Pasta(cfg));

    private void Log(string m) => log?.Invoke(m);

    /// <summary>Erro numa ação do robô: vai para o registro da tela e para o histórico (painel conta os erros).</summary>
    private void Falha(string mensagem, long? acessoId = null)
    {
        Log("Acessos: " + mensagem);
        try { Db.Evento(Movimentos.Erro, acessoId, mensagem, AcessosDb.Robo); } catch { /* o banco pode ser o problema */ }
    }

    /// <summary>A sincronização não rodou (THEx fora, relatório não baixou...): fica no histórico.</summary>
    public void RegistrarFalhaSincronizacao(string motivo) => Db.Evento(Movimentos.SincronizacaoFalhou, null, motivo, AcessosDb.Robo);

    // ---------------- Hóspedes ----------------

    /// <param name="simular">True = só diz o que faria (não fala com o UniFi nem grava).</param>
    /// <param name="origem">Null = sincronização do robô (THEx). Preenchido = feita à mão (ex.: "PDF manual: arquivo.pdf"), em nome do usuário logado.</param>
    public async Task<ResultadoSync> SincronizarHospedesAsync(IReadOnlyList<HospedesCasaParser.Reserva> reservas, DateTime agora,
        bool simular = false, CancellationToken ct = default, string? origem = null)
    {
        var hoje = DateOnly.FromDateTime(agora);
        var avisos = new List<string>();
        int criados = 0, atualizados = 0, removidos = 0, erros = 0;
        using var unifi = simular ? null : NovoUnifi();

        var ativos = Db.Ativos(TipoAcesso.Hospede).Where(a => a.Chave is not null).ToDictionary(a => a.Chave!);
        var vistos = new HashSet<string>();
        var noRelatorio = reservas.Sum(r => r.Hospedes.Count);

        foreach (var res in reservas)
            foreach (var h in res.Hospedes)
            {
                ct.ThrowIfCancellationRequested();
                // Mesmo nome duas vezes na reserva (acompanhante cadastrado com o nome do titular?): um voucher por linha (#2, #3...)
                var chave = Chave(res.Codigo, h.Sobrenome, h.Nome);
                for (var n = 2; vistos.Contains(chave); n++) chave = Chave(res.Codigo, h.Sobrenome, h.Nome) + "#" + n;
                if (chave.Contains('#')) avisos.Add($"Reserva {res.Codigo}: dois hóspedes com o mesmo nome — confira o cadastro no THEx (cada um recebe um voucher).");
                vistos.Add(chave);
                var removerEm = (h.Partida > hoje ? h.Partida : hoje).AddDays(1);

                if (ativos.TryGetValue(chave, out var a))
                {
                    var mudou = a.Uh != res.Uh || a.Partida != h.Partida || a.RemoverEm != removerEm || a.UltimoVisto != hoje;
                    a.Uh = res.Uh; a.Chegada = h.Chegada; a.Partida = h.Partida; a.RemoverEm = removerEm; a.UltimoVisto = hoje;
                    // Prorrogou além da validade do voucher → troca o voucher (o UniFi não estende a validade)
                    if (a.VoucherValidoAte is { } ate && ate < FimDoDia(removerEm))
                    {
                        if (simular) { avisos.Add($"[simulação] trocaria o voucher de {a.Identificacao} (prorrogação)."); atualizados++; continue; }
                        try
                        {
                            await TrocarVoucherAsync(unifi!, a, agora, "prorrogação até " + h.Partida.ToString("dd/MM"), ct);
                            atualizados++;
                        }
                        catch (Exception ex) { erros++; Falha($"Erro ao trocar voucher de {a.Identificacao}: {ex.Message}", a.Id); }
                        continue;
                    }
                    if (mudou && !simular) { Db.Atualizar(a); atualizados++; }
                    continue;
                }

                var novo = new Acesso
                {
                    Tipo = TipoAcesso.Hospede,
                    Nome = Capitalizar(h.Nome), Sobrenome = Capitalizar(h.Sobrenome),
                    Chave = chave, Reserva = res.Codigo, Uh = res.Uh, Chegada = h.Chegada, Partida = h.Partida,
                    RemoverEm = removerEm, UltimoVisto = hoje, CriadoEm = agora, CriadoPor = "robô",
                };
                novo.Identificacao = Db.IdentificacaoLivre(Identificacao(novo.Nome, novo.Sobrenome));
                if (simular) { criados++; continue; }
                try
                {
                    var v = await unifi!.CriarVoucherAsync(NomeVoucher(novo), MinutosAte(agora, FimDoDia(removerEm).AddDays(_ac.FolgaVoucherDias)), ct);
                    AplicarVoucher(novo, v, agora);
                    Db.Inserir(novo);
                    Db.Evento("Voucher criado", novo.Id, $"Hóspede {novo.Identificacao} · reserva {novo.Reserva} · UH {novo.Uh} · voucher {novo.CodigoFormatado} · até {removerEm.AddDays(-1):dd/MM}", AcessosDb.Robo);
                    criados++;
                }
                catch (Exception ex) { erros++; Falha($"Erro ao criar voucher de {novo.Identificacao} (reserva {novo.Reserva}): {ex.Message}"); }
            }

        // Quem sumiu do relatório saiu antes: apaga no dia seguinte ao último dia em que apareceu.
        // Proteção: relatório "vazio demais" (falha do THEx) não derruba os acessos de todo mundo.
        var ausentes = ativos.Values.Where(a => !vistos.Contains(a.Chave!)).ToList();
        var minimo = ativos.Count * _ac.ProtecaoQuedaPercentual / 100;
        if (ausentes.Count > 0 && (noRelatorio == 0 || (ativos.Count >= 10 && noRelatorio < minimo)))
            avisos.Add($"Relatório veio com {noRelatorio} hóspede(s) para {ativos.Count} acesso(s) ativo(s) — não removi ninguém por ausência (proteção).");
        else
            foreach (var a in ausentes)
            {
                // Saiu hoje (percebido agora) → perde o acesso amanhã; nunca depois da data que já estava marcada
                var ultimo = a.UltimoVisto ?? hoje;
                var rem = hoje.AddDays(1);
                if (a.RemoverEm is { } r && r <= rem) continue;
                a.RemoverEm = rem;
                if (simular) { atualizados++; continue; }
                Db.Atualizar(a);
                Db.Evento("Saída detectada", a.Id, $"{a.Identificacao} não está mais no relatório (visto por último {ultimo:dd/MM}) · remover em {rem:dd/MM}", AcessosDb.Robo);
                atualizados++;
            }

        var r2 = await RemoverVencidosAsync(agora, simular, unifi, ct);
        removidos += r2.Removidos; erros += r2.Erros;
        if (!simular)
            Db.Evento(Movimentos.Sincronizacao, null,
                (origem is null ? "" : origem + " · ") + $"{noRelatorio} hóspede(s) no relatório · {criados} criado(s) · {atualizados} atualizado(s) · {removidos} removido(s)" +
                (erros > 0 ? $" · {erros} erro(s)" : "") + (avisos.Count > 0 ? $" · {avisos.Count} aviso(s)" : ""), origem is null ? AcessosDb.Robo : null);
        return new ResultadoSync(criados, atualizados, removidos, erros, avisos);
    }

    // ---------------- Sincronização manual (PDF exportado do THEx) ----------------

    /// <summary>Prévia de um PDF do Hóspedes na Casa: o que tem nele e o que a sincronização faria.</summary>
    public sealed record PreviaPdf(string Arquivo, DateTime? GeradoEm, IReadOnlyList<HospedesCasaParser.Reserva> Reservas,
        ResultadoSync Simulacao, IReadOnlyList<string> Avisos, string? Bloqueio)
    {
        public int Hospedes => Reservas.Sum(r => r.Hospedes.Count);
        /// <summary>Pode aplicar? (Bloqueio = motivo para não aplicar, ex.: PDF de outro dia.)</summary>
        public bool PodeAplicar => Bloqueio is null;
    }

    /// <summary>
    /// Lê o PDF e simula a sincronização (não fala com o UniFi nem grava). Só aceita o relatório gerado hoje:
    /// um PDF antigo faria hóspedes que chegaram depois parecerem "saídos" e perderiam o acesso.
    /// </summary>
    public async Task<PreviaPdf> PreverPdfAsync(string arquivo, DateTime agora, CancellationToken ct = default)
    {
        if (!File.Exists(arquivo)) throw new FileNotFoundException("Arquivo não encontrado.", arquivo);
        if (!string.Equals(Path.GetExtension(arquivo), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Escolha o PDF do relatório Hóspedes na Casa exportado do THEx.");
        var parser = Reports.ReportParsers.Get("hospedes-casa") ?? throw new InvalidOperationException("Leitor do Hóspedes na Casa não encontrado.");
        var rel = parser.Parse(arquivo); // ReportFormatException se não for o relatório certo
        var reservas = HospedesCasaParser.Reservas(rel);
        string? bloqueio = null;
        if (rel.GeradoNoThexEm is { } g && g.Date != agora.Date)
            bloqueio = $"Este PDF foi gerado no THEx em {g:dd/MM/yyyy HH:mm}. Gere o relatório de hoje: com um PDF antigo, quem chegou depois pareceria ter saído e perderia o acesso.";
        else if (reservas.Count == 0)
            bloqueio = "O relatório não tem nenhum hóspede — nada a sincronizar (se o hotel não está vazio, confira o filtro no THEx).";
        var sim = await SincronizarHospedesAsync(reservas, agora, simular: true, ct);
        var avisos = rel.Avisos.Concat(sim.Avisos).ToList();
        if (rel.GeradoNoThexEm is null) avisos.Add("Não achei a data de geração no PDF — confira se é o relatório de hoje antes de aplicar.");
        return new PreviaPdf(arquivo, rel.GeradoNoThexEm, reservas, sim, avisos, bloqueio);
    }

    /// <summary>Aplica a prévia (cria/atualiza/remove vouchers no UniFi). Registrado no histórico em nome do usuário logado.</summary>
    public Task<ResultadoSync> SincronizarPdfAsync(PreviaPdf previa, DateTime agora, CancellationToken ct = default)
    {
        if (!previa.PodeAplicar) throw new InvalidOperationException(previa.Bloqueio);
        return SincronizarHospedesAsync(previa.Reservas, agora, simular: false, ct, origem: $"PDF manual ({Path.GetFileName(previa.Arquivo)})");
    }

    /// <summary>Apaga os vouchers cujo dia de remoção chegou (hóspedes e funcionários).</summary>
    public async Task<ResultadoSync> RemoverVencidosAsync(DateTime agora, bool simular = false, UnifiClient? unifi = null, CancellationToken ct = default)
    {
        var hoje = DateOnly.FromDateTime(agora);
        var vencidos = Db.Ativos().Where(a => a.RemoverEm is { } r && r <= hoje).ToList();
        if (simular || vencidos.Count == 0) return new ResultadoSync(0, 0, simular ? vencidos.Count : 0, 0, new());
        var proprio = unifi is null;
        unifi ??= NovoUnifi();
        int ok = 0, erros = 0;
        try
        {
            foreach (var a in vencidos)
            {
                try
                {
                    await DesligarAsync(unifi, a, ct);
                    a.Status = StatusAcesso.Removido; a.RemovidoEm = agora;
                    a.Motivo = a.Tipo == TipoAcesso.Hospede ? $"Partida {a.Partida:dd/MM}" : "Validade vencida";
                    Db.Atualizar(a);
                    Db.Evento("Voucher removido", a.Id, $"{a.Identificacao} · voucher {a.CodigoFormatado} · {a.Motivo}", AcessosDb.Robo);
                    ok++;
                }
                catch (Exception ex) { erros++; Falha($"Erro ao remover voucher de {a.Identificacao}: {ex.Message}", a.Id); }
            }
        }
        finally { if (proprio) unifi.Dispose(); }
        return new ResultadoSync(0, 0, ok, erros, new());
    }

    // ---------------- Funcionários ----------------

    /// <summary>Dados de um funcionário (tela de cadastro ou linha da planilha). Só nome e setor são obrigatórios.</summary>
    public sealed record DadosFuncionario(string Nome, string Setor, string? Documento = null, string? Matricula = null, string? Funcao = null, string? IdExterno = null);

    public Task<Acesso> CadastrarFuncionarioAsync(string nomeCompleto, string? documento, string setor, int? dias = null, CancellationToken ct = default)
        => CadastrarFuncionarioAsync(new DadosFuncionario(nomeCompleto, setor, documento), dias, "Funcionário cadastrado", ct);

    public async Task<Acesso> CadastrarFuncionarioAsync(DadosFuncionario d, int? dias, string evento, CancellationToken ct = default)
    {
        d = Limpar(d);
        if (d.Nome.Length < 2) throw new ArgumentException("Informe o nome.");
        if (d.Setor.Length == 0) throw new ArgumentException("Informe o setor.");
        if (FuncionarioAtivo(d) is { } existente)
            throw new InvalidOperationException($"Já existe um acesso ativo para esta pessoa ({existente.Identificacao}, {existente.Setor}). Use \"Trocar voucher\" ou desative o anterior.");

        var partes = d.Nome.Split(' ');
        var agora = DateTime.Now;
        var validade = dias ?? _ac.ValidadeFuncionarioDias;
        var a = new Acesso
        {
            Tipo = TipoAcesso.Funcionario,
            Nome = Capitalizar(partes[0]), Sobrenome = Capitalizar(string.Join(" ", partes.Skip(1))),
            Documento = d.Documento, Setor = d.Setor, Matricula = d.Matricula, Funcao = d.Funcao, IdExterno = d.IdExterno,
            RemoverEm = DateOnly.FromDateTime(agora).AddDays(validade),
            CriadoEm = agora, CriadoPor = AcessosDb.UsuarioAtual,
        };
        a.Identificacao = Db.IdentificacaoLivre(Identificacao(a.Nome, a.Sobrenome));
        using var unifi = NovoUnifi();
        var v = await unifi.CriarVoucherAsync(NomeVoucher(a), MinutosAte(agora, FimDoDia(a.RemoverEm.Value)), ct);
        AplicarVoucher(a, v, agora);
        Db.Inserir(a);
        Db.Evento(evento, a.Id, $"{a.Identificacao} · setor {a.Setor}"
            + (a.Matricula is null ? "" : $" · matrícula {a.Matricula}") + (a.Documento is null ? " · sem documento" : $" · doc {a.DocumentoMascarado}")
            + $" · voucher {a.CodigoFormatado} · até {a.RemoverEm:dd/MM/yyyy}");
        return a;
    }

    /// <summary>
    /// Mesma pessoa já com acesso ativo? Procura pelo Id da planilha, depois matrícula, depois documento;
    /// sem nenhum deles, pelo nome + setor.
    /// </summary>
    public Acesso? FuncionarioAtivo(DadosFuncionario d)
    {
        d = Limpar(d);
        var ativos = Db.Ativos(TipoAcesso.Funcionario);
        static string N(string? s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant().TrimStart('0');
        if (d.IdExterno is { } id && ativos.FirstOrDefault(f => string.Equals(f.IdExterno, id, StringComparison.OrdinalIgnoreCase)) is { } porId) return porId;
        if (d.Matricula is { } m && ativos.FirstOrDefault(f => f.Matricula is not null && N(f.Matricula) == N(m)) is { } porMatricula) return porMatricula;
        if (d.Documento is { } doc && ativos.FirstOrDefault(f => f.Documento is not null && N(f.Documento) == N(doc)) is { } porDoc) return porDoc;
        if (d.IdExterno is null && d.Matricula is null && d.Documento is null)
            return ativos.FirstOrDefault(f => Norm(f.NomeCompleto) == Norm(d.Nome) && Norm(f.Setor ?? "") == Norm(d.Setor));
        return null;
    }

    private static DadosFuncionario Limpar(DadosFuncionario d)
    {
        static string? Opc(string? s) => string.IsNullOrWhiteSpace(s) ? null : Regex.Replace(s.Trim(), @"\s+", " ");
        return new DadosFuncionario(Opc(d.Nome) ?? "", Opc(d.Setor) ?? "", Opc(d.Documento), Opc(d.Matricula), Opc(d.Funcao), Opc(d.IdExterno));
    }

    /// <summary>Apaga o voucher na hora e desconecta quem estiver usando (desligamento, código vazado...).</summary>
    public async Task DesativarAsync(long id, string motivo, CancellationToken ct = default)
    {
        var a = Db.Obter(id) ?? throw new InvalidOperationException("Acesso não encontrado.");
        if (!a.EstaAtivo) return;
        using var unifi = NovoUnifi();
        await DesligarAsync(unifi, a, ct);
        a.Status = StatusAcesso.Removido; a.RemovidoEm = DateTime.Now; a.Motivo = motivo;
        Db.Atualizar(a);
        Db.Evento("Acesso desativado", a.Id, $"{a.Identificacao} · voucher {a.CodigoFormatado} · motivo: {motivo}");
    }

    /// <summary>Gera um voucher novo para a mesma pessoa (o antigo é apagado). Funcionário: renova a validade.</summary>
    public async Task<Acesso> TrocarVoucherAsync(long id, string motivo, CancellationToken ct = default)
    {
        var a = Db.Obter(id) ?? throw new InvalidOperationException("Acesso não encontrado.");
        if (!a.EstaAtivo) throw new InvalidOperationException("Acesso já removido.");
        if (a.Tipo == TipoAcesso.Funcionario) a.RemoverEm = DateOnly.FromDateTime(DateTime.Now).AddDays(_ac.ValidadeFuncionarioDias);
        using var unifi = NovoUnifi();
        await TrocarVoucherAsync(unifi, a, DateTime.Now, motivo, ct, manual: true);
        return a;
    }

    private async Task TrocarVoucherAsync(UnifiClient unifi, Acesso a, DateTime agora, string motivo, CancellationToken ct, bool manual = false)
    {
        var antigo = a.CodigoFormatado;
        var ate = FimDoDia(a.RemoverEm!.Value).AddDays(a.Tipo == TipoAcesso.Hospede ? _ac.FolgaVoucherDias : 0);
        var v = await unifi.CriarVoucherAsync(NomeVoucher(a), MinutosAte(agora, ate), ct);
        if (a.VoucherId is not null) await unifi.ApagarVoucherAsync(a.VoucherId, ct);
        AplicarVoucher(a, v, agora);
        Db.Atualizar(a);
        Db.Evento("Voucher trocado", a.Id, $"{a.Identificacao} · {antigo} → {a.CodigoFormatado} · {motivo}", manual ? null : AcessosDb.Robo);
    }

    // ---------------- Conexões ----------------

    /// <summary>Lê os clientes do UniFi e registra quais dispositivos estão usando cada voucher (histórico de identificação).</summary>
    public async Task<(int Conectados, int SemVinculo)> ColetarConexoesAsync(CancellationToken ct = default)
    {
        using var unifi = NovoUnifi();
        var clientes = await unifi.ListarClientesAsync(ct);
        var porCodigo = Db.Ativos().Where(a => a.VoucherCodigo is not null).GroupBy(a => Digitos(a.VoucherCodigo!)).ToDictionary(g => g.Key, g => g.First());
        var porId = Db.Ativos().Where(a => a.VoucherId is not null).ToDictionary(a => a.VoucherId!);
        var agora = DateTime.Now;
        var tol = TimeSpan.FromMinutes(Math.Max(2, _ac.ColetarConexoesMinutos) * 3);
        int ok = 0, semVinculo = 0;
        foreach (var c in clientes.Where(c => c.Convidado && c.Autorizado))
        {
            Acesso? a = null;
            if (c.VoucherId is not null) porId.TryGetValue(c.VoucherId, out a);
            if (a is null && c.VoucherCodigo is not null) porCodigo.TryGetValue(Digitos(c.VoucherCodigo), out a);
            if (a is null) { semVinculo++; continue; }
            Db.RegistrarConexao(a.Id, c.Mac.ToLowerInvariant(), c.Ip, c.Nome, c.ConectadoDesde ?? agora, agora, tol);
            ok++;
        }
        Db.FecharConexoesNaoVistas(agora, tol);
        return (ok, semVinculo);
    }

    // ---------------- Auxiliares ----------------

    private async Task DesligarAsync(UnifiClient unifi, Acesso a, CancellationToken ct)
    {
        if (a.VoucherId is not null) await unifi.ApagarVoucherAsync(a.VoucherId, ct);
        // Derruba quem ainda estiver autorizado com esse voucher
        try
        {
            var dig = a.VoucherCodigo is null ? null : Digitos(a.VoucherCodigo);
            foreach (var c in (await unifi.ListarClientesAsync(ct)).Where(c => c.Convidado && c.Autorizado &&
                         ((a.VoucherId is not null && c.VoucherId == a.VoucherId) || (dig is not null && c.VoucherCodigo is not null && Digitos(c.VoucherCodigo) == dig))))
                await unifi.DesautorizarAsync(c.Id, ct);
        }
        catch (Exception ex) { Log($"Acessos: voucher de {a.Identificacao} apagado, mas não consegui desconectar os dispositivos: {ex.Message}"); }
    }

    private static void AplicarVoucher(Acesso a, UnifiVoucher v, DateTime agora)
    {
        a.VoucherId = v.Id;
        a.VoucherCodigo = v.Codigo;
        a.VoucherValidoAte = v.MinutosValidade is { } m ? (v.CriadoEm ?? agora).AddMinutes(m) : null;
    }

    private static DateTime FimDoDia(DateOnly d) => d.ToDateTime(new TimeOnly(23, 59));
    private static int MinutosAte(DateTime agora, DateTime ate) => (int)Math.Ceiling(Math.Max(60, (ate - agora).TotalMinutes));
    private static string Digitos(string s) => new(s.Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Nota do voucher no UniFi: dá para identificar a pessoa olhando direto no UniFi.</summary>
    private static string NomeVoucher(Acesso a) => a.Tipo == TipoAcesso.Hospede
        ? $"Hospede {a.Reserva} {a.Identificacao}"
        : $"Funcionario {Text.RemoveAccents(a.Setor ?? "")} {a.Identificacao}";

    public static string Chave(string reserva, string sobrenome, string nome) =>
        $"{reserva.Trim().ToUpperInvariant()}|{Norm(sobrenome)}|{Norm(nome)}";

    private static string Norm(string s) => Regex.Replace(Text.RemoveAccents(s).ToLowerInvariant(), "[^a-z0-9]+", " ").Trim();

    /// <summary>"Ana Paula" + "Silva Rodrigues" → ana.rodrigues</summary>
    public static string Identificacao(string nome, string sobrenome)
    {
        var p = Norm(nome).Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var u = Norm(sobrenome).Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        return string.Join(".", new[] { p, u }.Where(x => x != ""));
    }

    private static readonly HashSet<string> Minusculas = new(StringComparer.OrdinalIgnoreCase) { "da", "de", "do", "das", "dos", "e" };
    public static string Capitalizar(string s) => string.Join(" ", Regex.Split(s.Trim().ToLowerInvariant(), @"\s+")
        .Select((w, i) => i > 0 && Minusculas.Contains(w) ? w : w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
}
