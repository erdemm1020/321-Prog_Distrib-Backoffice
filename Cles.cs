using System;
using System.IO;
using System.Security.Cryptography;

namespace Backoffice;

// Paire de clés RSA du commerce, dans ~/.backoffice (hors de bin, pour qu'elle ne soit jamais effacée).
// private.pem : clé privée PKCS#8, jamais envoyée, sert à signer les messages.
// public.pem : clé publique, à mettre dans pubkeys/COM-XXXX.pub.pem du dépôt UMDD.
// Les deux fichiers peuvent être créés avec openssl :
//   openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out private.pem
//   openssl pkey -in private.pem -pubout -out public.pem
public static class Cles
{
    public static readonly string Dossier =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".backoffice");

    public static string CheminPrivee => Path.Combine(Dossier, "private.pem");
    public static string CheminPublique => Path.Combine(Dossier, "public.pem");

    // Charge la clé privée (à libérer avec using). Crée la paire si private.pem n'existe pas encore.
    public static RSA Charger()
    {
        var rsa = RSA.Create(2048);
        try
        {
            if (File.Exists(CheminPrivee))
            {
                rsa.ImportFromPem(File.ReadAllText(CheminPrivee));
            }
            else
            {
                Directory.CreateDirectory(Dossier);
                File.WriteAllText(CheminPrivee, rsa.ExportPkcs8PrivateKeyPem());
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(CheminPrivee, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                Console.WriteLine($"[Clés] Nouvelle paire créée dans {Dossier}");
            }

            // public.pem est recréé s'il manque, mais jamais écrasé
            if (!File.Exists(CheminPublique))
                File.WriteAllText(CheminPublique, rsa.ExportSubjectPublicKeyInfoPem());

            return rsa;
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    // Clé publique (PEM) correspondant à la clé privée
    public static string ClePublique()
    {
        using var rsa = Charger();
        return rsa.ExportSubjectPublicKeyInfoPem();
    }
}
