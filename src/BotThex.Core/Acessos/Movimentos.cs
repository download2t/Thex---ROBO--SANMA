namespace BotThex.Core.Acessos;

/// <summary>Tipo de movimento de um evento do registro, para o painel de Histórico.</summary>
public enum Movimento
{
    /// <summary>Voucher criado (hóspede da sincronização, funcionário cadastrado ou importado).</summary>
    Entrada,
    /// <summary>Voucher apagado automaticamente (dia seguinte à partida ou validade vencida).</summary>
    Saida,
    /// <summary>Acesso desativado à mão (com motivo).</summary>
    Inativacao,
    /// <summary>Código trocado (prorrogação, vazamento, pedido).</summary>
    Troca,
    /// <summary>Hóspede sumiu do relatório antes da partida prevista (sai no dia seguinte).</summary>
    SaidaAntecipada,
    Impressao,
    Sincronizacao,
    Erro,
    Outro,
}

public static class Movimentos
{
    public const string Sincronizacao = "Sincronização";
    public const string SincronizacaoFalhou = "Sincronização falhou";
    public const string Erro = "Erro";

    public static Movimento Classificar(string acao) => acao switch
    {
        "Voucher criado" => Movimento.Entrada,
        _ when acao.StartsWith("Funcionário cadastrado", StringComparison.Ordinal) || acao.StartsWith("Funcionário importado", StringComparison.Ordinal) => Movimento.Entrada,
        "Voucher removido" => Movimento.Saida,
        "Acesso desativado" => Movimento.Inativacao,
        "Voucher trocado" => Movimento.Troca,
        "Saída detectada" => Movimento.SaidaAntecipada,
        "Voucher impresso" => Movimento.Impressao,
        Sincronizacao => Movimento.Sincronizacao,
        SincronizacaoFalhou or Erro => Movimento.Erro,
        _ => Movimento.Outro,
    };

    public static string Nome(Movimento m) => m switch
    {
        Movimento.Entrada => "Entrada",
        Movimento.Saida => "Saída (automática)",
        Movimento.Inativacao => "Inativado",
        Movimento.Troca => "Troca de código",
        Movimento.SaidaAntecipada => "Saída antecipada",
        Movimento.Impressao => "Impressão",
        Movimento.Sincronizacao => "Sincronização",
        Movimento.Erro => "Erro",
        _ => "Sistema",
    };
}
