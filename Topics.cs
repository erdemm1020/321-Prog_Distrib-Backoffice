using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Backoffice;

public static class Topics
{
    // valeurs par défaut, remplacées par Data/topics.json s'il existe
    public static string Heure { get; private set; } = "umddcmid3b/timebackup";
    public static string Log { get; private set; } = "umddcmid3b/log";
    public static string Coop { get; private set; } = "umddcmid3b/coop";
    public static string Banque { get; private set; } = "umddcmid3b/bank";

    private static string Chemin => Path.Combine(JsonSer.dataFolder, "topics.json");

    // Coop et Banque sont null dans un ancien topics.json : on garde alors le topic par défaut
    private record Donnees(string Heure, string Log, string? Coop = null, string? Banque = null);

    // Change les topics. Retourne false si un topic est vide, contient + ou #, ou si deux topics sont pareils.
    public static bool Modifier(string? heure, string? log, string? coop, string? banque)
    {
        heure = heure?.Trim();
        log = log?.Trim();
        coop = coop?.Trim();
        banque = banque?.Trim();

        string?[] tous = { heure, log, coop, banque };
        if (!tous.All(EstValide) || tous.Distinct().Count() != tous.Length)
            return false;

        (Heure, Log, Coop, Banque) = (heure!, log!, coop!, banque!);
        return true;
    }

    public static void Enregistrer()
    {
        Directory.CreateDirectory(JsonSer.dataFolder);
        File.WriteAllText(Chemin, JsonSerializer.Serialize(new Donnees(Heure, Log, Coop, Banque), JsonSer.JsonOptions));
    }

    public static void Charger()
    {
        try
        {
            if (!File.Exists(Chemin)) return;

            var d = JsonSerializer.Deserialize<Donnees>(File.ReadAllText(Chemin), JsonSer.JsonOptions);
            if (d == null || !Modifier(d.Heure, d.Log, d.Coop ?? Coop, d.Banque ?? Banque))
                Console.WriteLine("topics.json incorrect : topics par défaut");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"topics.json illisible : {ex.Message}");
        }
    }

    private static bool EstValide(string? topic) =>
        !string.IsNullOrEmpty(topic) && topic.IndexOfAny(new[] { '+', '#' }) < 0;
}
