using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BotThex.Core.Acessos;

public enum TipoAcesso { Hospede, Funcionario }

public static class StatusAcesso
{
    public const string Ativo = "Ativo";
    public const string Removido = "Removido";
}

/// <summary>Um acesso ao Wi-Fi = uma pessoa + um voucher.</summary>
public sealed class Acesso
{
    public long Id { get; set; }
    public TipoAcesso Tipo { get; set; }
    public string Nome { get; set; } = "";
    public string Sobrenome { get; set; } = "";
    /// <summary>Identificação interna "primeiro.ultimo" (ana.rodrigues).</summary>
    public string Identificacao { get; set; } = "";
    /// <summary>Hóspede: reserva|sobrenome|nome normalizados — liga o hóspede do relatório ao registro.</summary>
    public string? Chave { get; set; }
    public string? Reserva { get; set; }
    public string? Uh { get; set; }
    public DateOnly? Chegada { get; set; }
    public DateOnly? Partida { get; set; }
    public string? Documento { get; set; }
    public string? Setor { get; set; }
    public string? Matricula { get; set; }
    public string? Funcao { get; set; }
    /// <summary>Id da pessoa no sistema de origem (coluna "Id" da planilha de colaboradores) — reconhece quem já foi importado.</summary>
    public string? IdExterno { get; set; }
    public string? VoucherId { get; set; }
    public string? VoucherCodigo { get; set; }
    /// <summary>Até quando o voucher vale com certeza (criação + validade).</summary>
    public DateTime? VoucherValidoAte { get; set; }
    /// <summary>Dia em que o robô apaga o voucher (hóspede: dia seguinte à partida).</summary>
    public DateOnly? RemoverEm { get; set; }
    public DateOnly? UltimoVisto { get; set; }
    public string Status { get; set; } = StatusAcesso.Ativo;
    public DateTime CriadoEm { get; set; }
    public string CriadoPor { get; set; } = "";
    public DateTime? RemovidoEm { get; set; }
    public string? Motivo { get; set; }

    public string NomeCompleto => $"{Nome} {Sobrenome}".Trim();
    public bool EstaAtivo => Status == StatusAcesso.Ativo;
    public string CodigoFormatado => VoucherCodigo is { Length: 10 } c && c.All(char.IsDigit) ? $"{c[..5]}-{c[5..]}" : VoucherCodigo ?? "";
    public string DocumentoMascarado => Mascarar(Documento);

    public static string Mascarar(string? doc)
    {
        if (string.IsNullOrWhiteSpace(doc)) return "";
        var d = new string(doc.Where(char.IsLetterOrDigit).ToArray());
        if (d.Length == 11 && d.All(char.IsDigit)) return $"***.{d[3..6]}.{d[6..9]}-**"; // CPF
        return d.Length <= 4 ? new string('*', d.Length) : new string('*', d.Length - 4) + d[^4..];
    }
}

public sealed record Conexao(long Id, long AcessoId, string Mac, string Ip, string Dispositivo, DateTime Inicio, DateTime UltimoVisto, DateTime? Fim);

public sealed record Evento(DateTime Quando, string Usuario, string Acao, long? AcessoId, string Detalhe);

public sealed record EventoAcesso(long Id, DateTime Quando, string Usuario, string Acao, long? AcessoId, string Detalhe,
    TipoAcesso? Tipo, string Nome, string? Identificacao, string? Reserva, string? Uh, string? Setor)
{
    public Movimento Movimento => Movimentos.Classificar(Acao);
}

/// <summary>
/// Registro local dos acessos (SQLite em PastaTrabalho\acessos). Tem dados pessoais: fica só neste servidor.
/// </summary>
public sealed class AcessosDb
{
    private readonly string _cs;

    public AcessosDb(string pasta)
    {
        Directory.CreateDirectory(pasta);
        Arquivo = Path.Combine(pasta, "acessos.db");
        _cs = new SqliteConnectionStringBuilder { DataSource = Arquivo, DefaultTimeout = 30, Pooling = false }.ToString();
        using var c = Abrir();
        Exec(c, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS acessos (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              tipo TEXT NOT NULL, nome TEXT NOT NULL, sobrenome TEXT NOT NULL, identificacao TEXT NOT NULL,
              chave TEXT, reserva TEXT, uh TEXT, chegada TEXT, partida TEXT, documento TEXT, setor TEXT,
              voucher_id TEXT, voucher_codigo TEXT, voucher_valido_ate TEXT, remover_em TEXT, ultimo_visto TEXT,
              status TEXT NOT NULL, criado_em TEXT NOT NULL, criado_por TEXT NOT NULL, removido_em TEXT, motivo TEXT);
            CREATE INDEX IF NOT EXISTS ix_acessos_chave ON acessos(chave);
            CREATE INDEX IF NOT EXISTS ix_acessos_status ON acessos(status);
            CREATE INDEX IF NOT EXISTS ix_acessos_voucher ON acessos(voucher_codigo);
            CREATE TABLE IF NOT EXISTS conexoes (
              id INTEGER PRIMARY KEY AUTOINCREMENT, acesso_id INTEGER NOT NULL, mac TEXT NOT NULL, ip TEXT, dispositivo TEXT,
              inicio TEXT NOT NULL, ultimo_visto TEXT NOT NULL, fim TEXT);
            CREATE INDEX IF NOT EXISTS ix_conexoes_acesso ON conexoes(acesso_id);
            CREATE INDEX IF NOT EXISTS ix_conexoes_aberta ON conexoes(fim);
            CREATE TABLE IF NOT EXISTS eventos (
              id INTEGER PRIMARY KEY AUTOINCREMENT, quando TEXT NOT NULL, usuario TEXT NOT NULL, acao TEXT NOT NULL, acesso_id INTEGER, detalhe TEXT);
            CREATE INDEX IF NOT EXISTS ix_eventos_acesso ON eventos(acesso_id);
            """);
        // Colunas novas (bancos criados por versões anteriores)
        var colunas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(acessos)";
            using var r = cmd.ExecuteReader();
            while (r.Read()) colunas.Add(r.GetString(1));
        }
        foreach (var col in new[] { "matricula", "funcao", "id_externo" })
            if (!colunas.Contains(col)) Exec(c, $"ALTER TABLE acessos ADD COLUMN {col} TEXT");
    }

    public string Arquivo { get; }

    private SqliteConnection Abrir()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    private static void Exec(SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    // ---------------- Acessos ----------------

    public List<Acesso> Listar(string? where = null, params (string, object?)[] ps)
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM acessos" + (where is null ? "" : " WHERE " + where) + " ORDER BY status, reserva, sobrenome, nome";
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        var l = new List<Acesso>();
        while (r.Read()) l.Add(Ler(r));
        return l;
    }

    public List<Acesso> Ativos(TipoAcesso? tipo = null) => tipo is null
        ? Listar("status = $s", ("$s", StatusAcesso.Ativo))
        : Listar("status = $s AND tipo = $t", ("$s", StatusAcesso.Ativo), ("$t", tipo.ToString()));

    public Acesso? Obter(long id) => Listar("id = $id", ("$id", id)).FirstOrDefault();

    /// <summary>Identificação livre entre os ATIVOS: ana.rodrigues, ana.rodrigues2, ...</summary>
    public string IdentificacaoLivre(string baseId)
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT identificacao FROM acessos WHERE status = $s AND (identificacao = $b OR identificacao LIKE $p)";
        cmd.Parameters.AddWithValue("$s", StatusAcesso.Ativo);
        cmd.Parameters.AddWithValue("$b", baseId);
        cmd.Parameters.AddWithValue("$p", baseId + "%");
        var usados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var r = cmd.ExecuteReader()) while (r.Read()) usados.Add(r.GetString(0));
        if (!usados.Contains(baseId)) return baseId;
        for (var i = 2; ; i++) if (!usados.Contains(baseId + i)) return baseId + i;
    }

    public long Inserir(Acesso a)
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO acessos (tipo, nome, sobrenome, identificacao, chave, reserva, uh, chegada, partida, documento, setor, matricula, funcao, id_externo,
              voucher_id, voucher_codigo, voucher_valido_ate, remover_em, ultimo_visto, status, criado_em, criado_por, removido_em, motivo)
            VALUES ($tipo, $nome, $sobrenome, $ident, $chave, $reserva, $uh, $chegada, $partida, $doc, $setor, $matricula, $funcao, $idext,
              $vid, $vcod, $vate, $remover, $visto, $status, $criado, $por, $removido, $motivo);
            SELECT last_insert_rowid();
            """;
        Parametros(cmd, a);
        a.Id = (long)cmd.ExecuteScalar()!;
        return a.Id;
    }

    public void Atualizar(Acesso a)
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE acessos SET tipo=$tipo, nome=$nome, sobrenome=$sobrenome, identificacao=$ident, chave=$chave, reserva=$reserva, uh=$uh,
              chegada=$chegada, partida=$partida, documento=$doc, setor=$setor, matricula=$matricula, funcao=$funcao, id_externo=$idext, voucher_id=$vid, voucher_codigo=$vcod, voucher_valido_ate=$vate,
              remover_em=$remover, ultimo_visto=$visto, status=$status, criado_em=$criado, criado_por=$por, removido_em=$removido, motivo=$motivo
            WHERE id=$id
            """;
        Parametros(cmd, a);
        cmd.Parameters.AddWithValue("$id", a.Id);
        cmd.ExecuteNonQuery();
    }

    private static void Parametros(SqliteCommand cmd, Acesso a)
    {
        void P(string n, object? v) => cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        P("$tipo", a.Tipo.ToString()); P("$nome", a.Nome); P("$sobrenome", a.Sobrenome); P("$ident", a.Identificacao);
        P("$chave", a.Chave); P("$reserva", a.Reserva); P("$uh", a.Uh); P("$chegada", D(a.Chegada)); P("$partida", D(a.Partida));
        P("$doc", a.Documento); P("$setor", a.Setor); P("$matricula", a.Matricula); P("$funcao", a.Funcao); P("$idext", a.IdExterno); P("$vid", a.VoucherId); P("$vcod", a.VoucherCodigo); P("$vate", T(a.VoucherValidoAte));
        P("$remover", D(a.RemoverEm)); P("$visto", D(a.UltimoVisto)); P("$status", a.Status); P("$criado", T(a.CriadoEm));
        P("$por", a.CriadoPor); P("$removido", T(a.RemovidoEm)); P("$motivo", a.Motivo);
    }

    private static Acesso Ler(SqliteDataReader r)
    {
        string? S(string n) => r[n] is DBNull ? null : (string)r[n];
        return new Acesso
        {
            Id = (long)r["id"],
            Tipo = Enum.Parse<TipoAcesso>(S("tipo")!),
            Nome = S("nome") ?? "", Sobrenome = S("sobrenome") ?? "", Identificacao = S("identificacao") ?? "",
            Chave = S("chave"), Reserva = S("reserva"), Uh = S("uh"),
            Chegada = PD(S("chegada")), Partida = PD(S("partida")),
            Documento = S("documento"), Setor = S("setor"), Matricula = S("matricula"), Funcao = S("funcao"), IdExterno = S("id_externo"),
            VoucherId = S("voucher_id"), VoucherCodigo = S("voucher_codigo"), VoucherValidoAte = PT(S("voucher_valido_ate")),
            RemoverEm = PD(S("remover_em")), UltimoVisto = PD(S("ultimo_visto")),
            Status = S("status") ?? StatusAcesso.Ativo, CriadoEm = PT(S("criado_em")) ?? DateTime.MinValue, CriadoPor = S("criado_por") ?? "",
            RemovidoEm = PT(S("removido_em")), Motivo = S("motivo"),
        };
    }

    // ---------------- Conexões ----------------

    /// <summary>Registra que o dispositivo (MAC) está usando o voucher do acesso agora. Sessão nova se a anterior já fechou.</summary>
    public void RegistrarConexao(long acessoId, string mac, string ip, string dispositivo, DateTime desde, DateTime agora, TimeSpan tolerancia)
    {
        using var c = Abrir();
        using var t = c.BeginTransaction();
        using var sel = c.CreateCommand();
        sel.Transaction = t;
        sel.CommandText = "SELECT id, ultimo_visto FROM conexoes WHERE acesso_id=$a AND mac=$m AND fim IS NULL ORDER BY id DESC LIMIT 1";
        sel.Parameters.AddWithValue("$a", acessoId);
        sel.Parameters.AddWithValue("$m", mac);
        long? id = null; DateTime? visto = null;
        using (var r = sel.ExecuteReader()) if (r.Read()) { id = r.GetInt64(0); visto = PT(r.GetString(1)); }

        using var cmd = c.CreateCommand();
        cmd.Transaction = t;
        if (id is not null && visto is not null && agora - visto.Value <= tolerancia)
        {
            cmd.CommandText = "UPDATE conexoes SET ultimo_visto=$v, ip=$ip, dispositivo=$d WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", id);
        }
        else
        {
            if (id is not null) Exec(c, "UPDATE conexoes SET fim=ultimo_visto WHERE id=$id", ("$id", id));
            cmd.CommandText = "INSERT INTO conexoes (acesso_id, mac, ip, dispositivo, inicio, ultimo_visto) VALUES ($a, $m, $ip, $d, $i, $v)";
            cmd.Parameters.AddWithValue("$a", acessoId);
            cmd.Parameters.AddWithValue("$m", mac);
            cmd.Parameters.AddWithValue("$i", T(desde < agora ? desde : agora));
        }
        cmd.Parameters.AddWithValue("$v", T(agora));
        cmd.Parameters.AddWithValue("$ip", ip);
        cmd.Parameters.AddWithValue("$d", dispositivo);
        cmd.ExecuteNonQuery();
        t.Commit();
    }

    /// <summary>Fecha as sessões que não apareceram na última coleta.</summary>
    public void FecharConexoesNaoVistas(DateTime agora, TimeSpan tolerancia)
    {
        using var c = Abrir();
        Exec(c, "UPDATE conexoes SET fim=ultimo_visto WHERE fim IS NULL AND ultimo_visto < $lim", ("$lim", T(agora - tolerancia)));
    }

    public List<Conexao> Conexoes(long acessoId)
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM conexoes WHERE acesso_id=$a ORDER BY inicio DESC";
        cmd.Parameters.AddWithValue("$a", acessoId);
        using var r = cmd.ExecuteReader();
        var l = new List<Conexao>();
        while (r.Read())
            l.Add(new Conexao((long)r["id"], (long)r["acesso_id"], (string)r["mac"], r["ip"] as string ?? "", r["dispositivo"] as string ?? "",
                PT((string)r["inicio"])!.Value, PT((string)r["ultimo_visto"])!.Value, PT(r["fim"] as string)));
        return l;
    }

    /// <summary>Quantos dispositivos de cada acesso estão conectados agora (sessões abertas).</summary>
    public Dictionary<long, int> ConectadosAgora()
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT acesso_id, COUNT(DISTINCT mac) FROM conexoes WHERE fim IS NULL GROUP BY acesso_id";
        using var r = cmd.ExecuteReader();
        var d = new Dictionary<long, int>();
        while (r.Read()) d[r.GetInt64(0)] = r.GetInt32(1);
        return d;
    }

    // ---------------- Eventos (auditoria) ----------------

    /// <summary>
    /// Quem está usando o robô (login da janela + usuário do Windows). Ações manuais ficam registradas em nome dele;
    /// o que o robô faz sozinho (sincronização) é registrado como "robô".
    /// </summary>
    public static string UsuarioAtual { get; set; } = Environment.UserName;
    public const string Robo = "robô";

    public void Evento(string acao, long? acessoId, string detalhe, string? usuario = null, DateTime? quando = null)
    {
        using var c = Abrir();
        Exec(c, "INSERT INTO eventos (quando, usuario, acao, acesso_id, detalhe) VALUES ($q, $u, $a, $id, $d)",
            ("$q", T(quando ?? DateTime.Now)), ("$u", usuario ?? UsuarioAtual), ("$a", acao), ("$id", acessoId), ("$d", detalhe));
    }

    /// <summary>Eventos de um período com os dados do acesso (para o painel de Histórico), mais recentes primeiro.</summary>
    public List<EventoAcesso> EventosPeriodo(DateTime de, DateTime ate)
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT e.id, e.quando, e.usuario, e.acao, e.acesso_id, e.detalhe, a.tipo, a.nome, a.sobrenome, a.identificacao, a.reserva, a.uh, a.setor
            FROM eventos e LEFT JOIN acessos a ON a.id = e.acesso_id
            WHERE e.quando >= $de AND e.quando < $ate ORDER BY e.quando DESC, e.id DESC
            """;
        cmd.Parameters.AddWithValue("$de", T(de));
        cmd.Parameters.AddWithValue("$ate", T(ate));
        using var r = cmd.ExecuteReader();
        var l = new List<EventoAcesso>();
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        while (r.Read())
            l.Add(new EventoAcesso(r.GetInt64(0), PT(r.GetString(1))!.Value, r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt64(4), S(5) ?? "",
                S(6) is { } t && Enum.TryParse<TipoAcesso>(t, out var tipo) ? tipo : null,
                $"{S(7)} {S(8)}".Trim(), S(9), S(10), S(11), S(12)));
        return l;
    }

    public List<Evento> Eventos(long? acessoId = null, int max = 500)
    {
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT quando, usuario, acao, acesso_id, detalhe FROM eventos" + (acessoId is null ? "" : " WHERE acesso_id=$a") + " ORDER BY id DESC LIMIT $max";
        if (acessoId is not null) cmd.Parameters.AddWithValue("$a", acessoId);
        cmd.Parameters.AddWithValue("$max", max);
        using var r = cmd.ExecuteReader();
        var l = new List<Evento>();
        while (r.Read()) l.Add(new Evento(PT(r.GetString(0))!.Value, r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt64(3), r.IsDBNull(4) ? "" : r.GetString(4)));
        return l;
    }

    /// <summary>Apaga o que passou do prazo de guarda (acessos removidos, conexões e eventos antigos).</summary>
    public int LimparAntigos(int dias)
    {
        var lim = T(DateTime.Now.AddDays(-dias));
        using var c = Abrir();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            DELETE FROM conexoes WHERE fim IS NOT NULL AND fim < $lim;
            DELETE FROM eventos WHERE quando < $lim;
            DELETE FROM acessos WHERE status = $rem AND removido_em < $lim AND id NOT IN (SELECT acesso_id FROM conexoes);
            """;
        cmd.Parameters.AddWithValue("$lim", lim);
        cmd.Parameters.AddWithValue("$rem", StatusAcesso.Removido);
        return cmd.ExecuteNonQuery();
    }

    // ---------------- Datas ----------------

    private static string? D(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string? T(DateTime? d) => d?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    private static DateOnly? PD(string? s) => s is null ? null : DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateTime? PT(string? s) => s is null ? null : DateTime.ParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
