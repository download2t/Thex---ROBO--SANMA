using System.Runtime.InteropServices;
using System.Text;

namespace BotThex.Core.Config;

/// <summary>
/// Guarda usuário/senha do THEx no Gerenciador de Credenciais do Windows (criptografado por usuário do Windows).
/// A senha nunca fica em arquivo nem no código.
/// </summary>
public static class CredentialStore
{
    public const string Target = "BotThex:THEx";

    public static void Save(string usuario, string senha) => Save(Target, usuario, senha);
    public static (string Usuario, string Senha)? Load() => Load(Target);
    public static bool Exists() => Load() is not null;
    public static void Delete() => Delete(Target);

    // ---- Genéricos (qualquer "alvo" no Gerenciador de Credenciais) ----

    public static void Save(string target, string usuario, string senha)
    {
        var secret = Encoding.Unicode.GetBytes(senha);
        var blob = Marshal.AllocHGlobal(secret.Length);
        try
        {
            Marshal.Copy(secret, 0, blob, secret.Length);
            var cred = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = target,
                UserName = usuario,
                CredentialBlob = blob,
                CredentialBlobSize = secret.Length,
                Persist = CRED_PERSIST_LOCAL_MACHINE,
            };
            if (!CredWrite(ref cred, 0))
                throw new InvalidOperationException($"Falha ao gravar credencial (erro {Marshal.GetLastWin32Error()}).");
        }
        finally
        {
            Array.Clear(secret);
            Marshal.FreeHGlobal(blob);
        }
    }

    public static (string Usuario, string Senha)? Load(string target)
    {
        if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var ptr)) return null;
        try
        {
            var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            var senha = cred.CredentialBlobSize > 0
                ? Marshal.PtrToStringUni(cred.CredentialBlob, cred.CredentialBlobSize / 2)
                : "";
            return (cred.UserName ?? "", senha);
        }
        finally { CredFree(ptr); }
    }

    public static void Delete(string target) => CredDelete(target, CRED_TYPE_GENERIC, 0);

    private const int CRED_TYPE_GENERIC = 1;
    private const int CRED_PERSIST_LOCAL_MACHINE = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
