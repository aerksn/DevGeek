using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace OtterMonitor.App;

internal sealed class CommandModelKey(string directory, ServiceModel model = ServiceModel.Luna)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OtterMonitor.CommandModel.v1");
    private string FilePath => Path.Combine(directory, model == ServiceModel.Jev ? "service-jev.bin" : "command-model.bin");
    public bool Exists => File.Exists(FilePath);

    public string? Read()
    {
        if (!Exists) return null;
        if (new FileInfo(FilePath).Length > 4096) throw new InvalidDataException(UiText.T("Modellens sparade API-nyckel kunde inte läsas."));
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public void Save(string key)
    {
        var plain = Encoding.UTF8.GetBytes(key);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        Directory.CreateDirectory(directory);
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, encrypted);
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public void Clear() => File.Delete(FilePath);
}
