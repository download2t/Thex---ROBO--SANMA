namespace BotThex.Core.Reports.Rds;

/// <summary>RDS - Resumo Diário de Situação. Valores exatamente como o THEx mostra (receitas vêm negativas).</summary>
public sealed class RdsDados
{
    public string Hotel { get; set; } = "";
    public RdsGrupo Servicos { get; set; } = new();
    public RdsGrupo AlimentosBebidas { get; set; } = new();
    public RdsGrupo Pagamentos { get; set; } = new();
    public List<RdsIndicador> Estatisticas { get; set; } = new();
    public List<RdsPrevisao> PrevisaoOcupacao { get; set; } = new();
}

public sealed class RdsGrupo
{
    public List<RdsLinha> Linhas { get; set; } = new();
    public RdsLinha? Subtotal { get; set; }
}

public sealed class RdsLinha
{
    public string Nome { get; set; } = "";
    public string Chave { get; set; } = "";
    public decimal? TotalBruto { get; set; }
    public decimal? Desconto { get; set; }
    public decimal? Estornos { get; set; }
    /// <summary>Coluna "+" da tabela de Pagamentos.</summary>
    public decimal? Ajuste { get; set; }
    public decimal? TotalLiquido { get; set; }
    /// <summary>Coluna "%" da tabela de Pagamentos (participação no total).</summary>
    public decimal? Percentual { get; set; }
    public decimal? Mensal { get; set; }
    public decimal? Anual { get; set; }
}

public sealed class RdsIndicador
{
    public string Nome { get; set; } = "";
    public string Chave { get; set; } = "";
    public decimal? Diario { get; set; }
    public decimal? Mensal { get; set; }
    public decimal? Anual { get; set; }
}

public sealed class RdsPrevisao
{
    public DateOnly Data { get; set; }
    public int? Ocupacao { get; set; }
    public decimal? Percentual { get; set; }
}
