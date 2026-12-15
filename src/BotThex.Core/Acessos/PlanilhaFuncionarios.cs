using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BotThex.Core.Pdf;

namespace BotThex.Core.Acessos;

public enum SituacaoImportacao { Novo, JaCadastrado, Repetido, Invalido }

public sealed record LinhaImportacao(int Linha, AcessosServico.DadosFuncionario Dados, SituacaoImportacao Situacao, string Observacao, Acesso? Existente = null);

public sealed record PreviaImportacao(
    IReadOnlyDictionary<string, string> Colunas,
    IReadOnlyList<LinhaImportacao> Linhas,
    /// <summary>Funcionários importados antes (têm Id ou matrícula) com acesso ativo, mas que não estão mais na planilha.</summary>
    IReadOnlyList<Acesso> ForaDaPlanilha);

/// <summary>
/// Planilha de colaboradores (.xlsx ou .csv). As colunas são achadas pelo nome do cabeçalho, em qualquer ordem:
/// Nome (obrigatória), Setor, Função, CPF/Documento, Matrícula, Id. CPF é opcional.
/// Outras colunas (e-mail, data de admissão...) são ignoradas — não ficam guardadas.
/// </summary>
public static class PlanilhaFuncionarios
{
    private static readonly (string Campo, string[] Nomes)[] Aliases =
    {
        ("Nome", new[] { "nome", "nome completo", "colaborador", "funcionario", "nome do colaborador", "nome do funcionario" }),
        ("Setor", new[] { "setor", "departamento", "area", "depto" }),
        ("Função", new[] { "funcao", "cargo" }),
        ("Documento", new[] { "cpf", "documento", "doc", "rg", "cpf/documento" }),
        ("Matrícula", new[] { "matricula", "registro", "chapa", "cod funcionario", "codigo funcionario" }),
        ("Id", new[] { "id", "uuid", "id colaborador", "id funcionario" }),
    };

    public static readonly string[] CabecalhoModelo = { "Nome", "Setor", "Função", "CPF", "Matrícula" };

    /// <summary>Cria uma planilha-modelo (CSV com ; que abre direto no Excel).</summary>
    public static void SalvarModelo(string caminho)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(";", CabecalhoModelo));
        sb.AppendLine("Maria Exemplo da Silva;Recepção;Recepcionista;;1001");
        sb.AppendLine("João Exemplo Souza;Governança;Camareiro;123.456.789-00;1002");
        File.WriteAllText(caminho, sb.ToString(), new UTF8Encoding(true));
    }

    public static PreviaImportacao Prever(string arquivo, AcessosServico servico)
    {
        var tabela = LerTabela(arquivo);
        var iCab = tabela.Take(10).ToList().FindIndex(r => r.Any(c => Campo(c) == "Nome"));
        if (iCab < 0) throw new InvalidOperationException("Não achei a coluna \"Nome\" nas primeiras linhas da planilha.");
        var cab = tabela[iCab];
        var idx = new Dictionary<string, int>();
        for (var i = 0; i < cab.Length; i++)
            if (Campo(cab[i]) is { } campo && !idx.ContainsKey(campo)) idx[campo] = i;
        var colunas = idx.ToDictionary(kv => kv.Key, kv => cab[kv.Value].Trim());

        string? Valor(string[] r, string campo) => idx.TryGetValue(campo, out var i) && i < r.Length && !string.IsNullOrWhiteSpace(r[i]) ? r[i].Trim() : null;

        var linhas = new List<LinhaImportacao>();
        var vistos = new Dictionary<string, int>();
        for (var i = iCab + 1; i < tabela.Count; i++)
        {
            var r = tabela[i];
            if (r.All(string.IsNullOrWhiteSpace)) continue;
            var d = new AcessosServico.DadosFuncionario(Valor(r, "Nome") ?? "", Valor(r, "Setor") ?? "", Valor(r, "Documento"), Valor(r, "Matrícula"), Valor(r, "Função"), Valor(r, "Id"));
            var n = i + 1; // número da linha como aparece no Excel
            if (d.Nome.Trim().Length < 2) { linhas.Add(new(n, d, SituacaoImportacao.Invalido, "Sem nome — ignorada")); continue; }
            if (string.IsNullOrWhiteSpace(d.Setor)) d = d with { Setor = "Sem setor" };

            var chave = d.IdExterno is { } id ? "id:" + id.ToUpperInvariant()
                : d.Matricula is { } m ? "mat:" + m.TrimStart('0')
                : d.Documento is { } doc ? "doc:" + new string(doc.Where(char.IsLetterOrDigit).ToArray())
                : "nome:" + Text.RemoveAccents(d.Nome + "|" + d.Setor).ToLowerInvariant();
            if (vistos.TryGetValue(chave, out var primeira)) { linhas.Add(new(n, d, SituacaoImportacao.Repetido, $"Repetida (igual à linha {primeira})")); continue; }
            vistos[chave] = n;

            if (servico.FuncionarioAtivo(d) is { } existente)
                linhas.Add(new(n, d, SituacaoImportacao.JaCadastrado, $"Já tem acesso ({existente.Identificacao} · {existente.CodigoFormatado})", existente));
            else
                linhas.Add(new(n, d, SituacaoImportacao.Novo, d.Documento is null ? "Novo (sem CPF)" : "Novo"));
        }

        // Quem foi importado antes (tem Id/matrícula) e saiu da planilha: candidato a desativar (o usuário decide)
        var ids = linhas.Where(l => l.Situacao != SituacaoImportacao.Invalido).Select(l => l.Dados.IdExterno?.ToUpperInvariant()).Where(x => x is not null).ToHashSet();
        var mats = linhas.Where(l => l.Situacao != SituacaoImportacao.Invalido).Select(l => l.Dados.Matricula?.TrimStart('0')).Where(x => x is not null).ToHashSet();
        var usaId = idx.ContainsKey("Id"); var usaMat = idx.ContainsKey("Matrícula");
        var fora = servico.Db.Ativos(TipoAcesso.Funcionario).Where(f =>
                (usaId && f.IdExterno is not null && !ids.Contains(f.IdExterno.ToUpperInvariant())) ||
                (!usaId && usaMat && f.Matricula is not null && !mats.Contains(f.Matricula.TrimStart('0'))))
            .ToList();
        return new PreviaImportacao(colunas, linhas, fora);
    }

    private static string? Campo(string cabecalho)
    {
        var n = Regex.Replace(Text.RemoveAccents(cabecalho ?? "").ToLowerInvariant(), @"[^a-z0-9/]+", " ").Trim();
        return Aliases.FirstOrDefault(a => a.Nomes.Contains(n)).Campo;
    }

    // ---------------- Leitura ----------------

    public static List<string[]> LerTabela(string arquivo) => Path.GetExtension(arquivo).ToLowerInvariant() switch
    {
        ".xlsx" or ".xlsm" => LerXlsx(arquivo),
        ".csv" or ".txt" => LerCsv(arquivo),
        ".xls" => throw new InvalidOperationException("Formato .xls antigo: abra no Excel e salve como .xlsx ou .csv."),
        _ => throw new InvalidOperationException("Use uma planilha .xlsx ou .csv."),
    };

    /// <summary>Primeira aba do .xlsx (Open XML), sem depender do Excel instalado.</summary>
    private static List<string[]> LerXlsx(string arquivo)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace nsR = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace nsPr = "http://schemas.openxmlformats.org/package/2006/relationships";
        using var fs = new FileStream(arquivo, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // abre mesmo com o Excel aberto
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        XDocument Xml(string nome) => XDocument.Load((zip.GetEntry(nome) ?? throw new InvalidOperationException($"Planilha inválida (falta {nome}).")).Open());

        var compartilhadas = zip.GetEntry("xl/sharedStrings.xml") is null ? new List<string>()
            : Xml("xl/sharedStrings.xml").Root!.Elements(ns + "si").Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))).ToList();

        // Primeira aba: workbook.xml → id → workbook.xml.rels → caminho
        var aba = Xml("xl/workbook.xml").Root!.Element(ns + "sheets")!.Elements(ns + "sheet").First();
        var rid = aba.Attribute(nsR + "id")!.Value;
        var alvo = Xml("xl/_rels/workbook.xml.rels").Root!.Elements(nsPr + "Relationship").First(r => r.Attribute("Id")!.Value == rid).Attribute("Target")!.Value;
        var caminho = alvo.StartsWith('/') ? alvo.TrimStart('/') : "xl/" + alvo;

        var linhas = new List<string[]>();
        foreach (var row in Xml(caminho).Root!.Element(ns + "sheetData")!.Elements(ns + "row"))
        {
            var celulas = new SortedDictionary<int, string>();
            var proxima = 0;
            foreach (var c in row.Elements(ns + "c"))
            {
                var col = c.Attribute("r") is { } r ? Coluna(r.Value) : proxima;
                proxima = col + 1;
                var t = c.Attribute("t")?.Value;
                var v = c.Element(ns + "v")?.Value;
                celulas[col] = t switch
                {
                    "s" when int.TryParse(v, out var i) && i < compartilhadas.Count => compartilhadas[i],
                    "inlineStr" => string.Concat(c.Descendants(ns + "t").Select(x => x.Value)),
                    _ => v is not null && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) && num == Math.Floor(num) && Math.Abs(num) < 1e15
                        ? ((long)num).ToString(CultureInfo.InvariantCulture) : v ?? "",
                };
            }
            linhas.Add(celulas.Count == 0 ? Array.Empty<string>() : Enumerable.Range(0, celulas.Keys.Max() + 1).Select(i => celulas.GetValueOrDefault(i, "")).ToArray());
        }
        return linhas;
    }

    private static int Coluna(string referencia)
    {
        var n = 0;
        foreach (var ch in referencia.TakeWhile(char.IsLetter)) n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        return n - 1;
    }

    /// <summary>CSV com ; ou , (o que aparecer mais no cabeçalho), aspas e UTF-8/ANSI.</summary>
    private static List<string[]> LerCsv(string arquivo)
    {
        var bytes = File.ReadAllBytes(arquivo);
        string texto;
        try { texto = new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException) { texto = Encoding.Latin1.GetString(bytes); }
        var primeira = texto.Split('\n')[0];
        var sep = primeira.Count(ch => ch == ';') >= primeira.Count(ch => ch == ',') ? ';' : ',';

        var linhas = new List<string[]>();
        var atual = new List<string>();
        var campo = new StringBuilder();
        var aspas = false;
        for (var i = 0; i < texto.Length; i++)
        {
            var ch = texto[i];
            if (aspas)
            {
                if (ch == '"' && i + 1 < texto.Length && texto[i + 1] == '"') { campo.Append('"'); i++; }
                else if (ch == '"') aspas = false;
                else campo.Append(ch);
            }
            else if (ch == '"') aspas = true;
            else if (ch == sep) { atual.Add(campo.ToString()); campo.Clear(); }
            else if (ch == '\n') { atual.Add(campo.ToString().TrimEnd('\r')); campo.Clear(); linhas.Add(atual.ToArray()); atual.Clear(); }
            else campo.Append(ch);
        }
        if (campo.Length > 0 || atual.Count > 0) { atual.Add(campo.ToString().TrimEnd('\r')); linhas.Add(atual.ToArray()); }
        return linhas;
    }
}
