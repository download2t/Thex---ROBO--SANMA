using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using BotThex.Core.Acessos;

namespace BotThex.Tray;

/// <summary>
/// Login da janela do robô (versão de teste): usuários fixos no código, sem banco.
/// TODO: trocar por usuários em banco, senha forte com hash lento (PBKDF2/Argon2) e política de bloqueio.
/// O que o robô faz sozinho (agenda, sincronização automática) não depende do login.
/// </summary>
internal static class Sessao
{
    public sealed record Usuario(string Login, string Nome, string Perfil, string HashSenha);

    // Senha guardada como SHA-256 de "BotThex|login|senha" (não fica em texto puro no executável).
    private static readonly Usuario[] Usuarios =
    {
        new("admin", "Administrador", "Admin", "2527F844C301E42B5D4ADA979DE0449A1133113B2EF414AB8C08A683E8127DA3"),
    };

    /// <summary>Sem usar o computador por este tempo, a sessão fecha e a janela pede login de novo.</summary>
    public static readonly TimeSpan Inatividade = TimeSpan.FromMinutes(15);

    public static Usuario? Atual { get; private set; }
    public static bool Logado => Atual is not null;
    public static event Action? Mudou;

    private static int _tentativasErradas;
    private static DateTime _bloqueadoAte;

    /// <summary>Confere usuário e senha. Null = ok; senão, a mensagem de erro para a tela.</summary>
    public static string? Entrar(string login, string senha)
    {
        if (DateTime.Now < _bloqueadoAte)
            return $"Muitas tentativas erradas. Tente de novo em {Math.Ceiling((_bloqueadoAte - DateTime.Now).TotalSeconds):0} s.";
        login = (login ?? "").Trim().ToLowerInvariant();
        var u = Usuarios.FirstOrDefault(x => x.Login == login);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"BotThex|{login}|{senha}")));
        if (u is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(u.HashSenha)))
        {
            if (++_tentativasErradas >= 5) { _bloqueadoAte = DateTime.Now.AddSeconds(30); _tentativasErradas = 0; }
            return "Usuário ou senha incorretos.";
        }
        _tentativasErradas = 0;
        Atual = u;
        AcessosDb.UsuarioAtual = $"{u.Login} ({Environment.UserName})";
        Mudou?.Invoke();
        return null;
    }

    // ---------------- Lembrar a senha neste computador ----------------
    // Fica no Gerenciador de Credenciais do Windows (protegido pelo usuário do Windows), como as chaves do THEx e do UniFi.
    private const string AlvoSalvo = "BotThex:Login";

    /// <summary>Usuário e senha lembrados neste computador (null = nada salvo).</summary>
    public static (string Login, string Senha)? Salvo()
    {
        try { return BotThex.Core.Config.CredentialStore.Load(AlvoSalvo); } catch { return null; }
    }

    public static void Lembrar(string login, string senha)
    {
        try { BotThex.Core.Config.CredentialStore.Save(AlvoSalvo, login.Trim().ToLowerInvariant(), senha); } catch { /* sem cofre: só não lembra */ }
    }

    public static void Esquecer()
    {
        try { BotThex.Core.Config.CredentialStore.Delete(AlvoSalvo); } catch { }
    }

    public static void Sair()
    {
        if (Atual is null) return;
        Atual = null;
        AcessosDb.UsuarioAtual = Environment.UserName;
        Mudou?.Invoke();
    }

    /// <summary>Garante login (mostra a tela se preciso). False = o usuário desistiu.</summary>
    public static bool Garantir(IWin32Window? dono = null)
    {
        if (Logado) return true;
        using var f = new LoginForm();
        return (dono is null ? f.ShowDialog() : f.ShowDialog(dono)) == DialogResult.OK && Logado;
    }

    /// <summary>Tempo desde a última tecla/mouse no Windows (para fechar a sessão por inatividade).</summary>
    public static TimeSpan TempoOcioso()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
}
