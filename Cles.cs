using System;
using System.IO;
using System.Security.Cryptography;

namespace Backoffice;

// Paire de clés RSA du commerce. La clé privée reste dans Data/cle-privee.pem et n'est jamais envoyée.
public static class Cles
{
    private static string Chemin => Path.Combine(JsonSer.dataFolder, "cle-privee.pem");

    // Retourne la clé publique (PEM). Crée la paire de clés au premier appel.
    public static string ClePublique()
    {
        using var rsa = RSA.Create(2048);

        if (File.Exists(Chemin))
        {
            rsa.ImportFromPem(File.ReadAllText(Chemin));
        }
        else
        {
            Directory.CreateDirectory(JsonSer.dataFolder);
            File.WriteAllText(Chemin, rsa.ExportPkcs8PrivateKeyPem());
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Chemin, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return rsa.ExportSubjectPublicKeyInfoPem();
    }
}
