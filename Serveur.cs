using System;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Backoffice;

// Adresse et port du serveur MQTT
public static class Serveur
{
    // valeurs par défaut, remplacées par Data/serveur.json s'il existe
    public static string Adresse { get; private set; } = "localhost";
    public static int Port { get; private set; } = 1883;

    private static string Chemin => Path.Combine(JsonSer.dataFolder, "serveur.json");

    private record Donnees(string Adresse, int Port);

    // Adresse = nom ou IP, sans "mqtt://" ni port. Port de 1 à 65535.
    public static bool EstValide(string? adresse, string? port) =>
        Uri.CheckHostName(adresse?.Trim()) != UriHostNameType.Unknown &&
        int.TryParse(port?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int p) &&
        p is >= 1 and <= 65535;

    // Change le serveur. Retourne false (sans rien changer) si une valeur est incorrecte.
    public static bool Modifier(string? adresse, string? port)
    {
        if (!EstValide(adresse, port)) return false;

        (Adresse, Port) = (adresse!.Trim(), int.Parse(port!.Trim(), CultureInfo.InvariantCulture));
        return true;
    }

    public static void Enregistrer()
    {
        Directory.CreateDirectory(JsonSer.dataFolder);
        File.WriteAllText(Chemin, JsonSerializer.Serialize(new Donnees(Adresse, Port), JsonSer.JsonOptions));
    }

    public static void Charger()
    {
        try
        {
            if (!File.Exists(Chemin)) return;

            var d = JsonSerializer.Deserialize<Donnees>(File.ReadAllText(Chemin), JsonSer.JsonOptions);
            if (d == null || !Modifier(d.Adresse, d.Port.ToString(CultureInfo.InvariantCulture)))
                Console.WriteLine("serveur.json incorrect : serveur par défaut");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"serveur.json illisible : {ex.Message}");
        }
    }
}
