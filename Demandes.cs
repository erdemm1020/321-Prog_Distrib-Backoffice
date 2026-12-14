using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Backoffice;

// Envoie une demande à un service et attend SA réponse : même ref, adressée à nous, signée par lui.
public class Demandes
{
    private readonly Dictionary<string, (string Service, TaskCompletionSource<Coop.Reponse> Reponse)> _enAttente = new();
    private readonly object _verrou = new();

    // clés publiques des services (copies du dossier pubkeys du dépôt UMDD)
    private readonly Func<string, string?> _clePublique;

    public Demandes(Func<string, string?>? clePublique = null) => _clePublique = clePublique ?? ClePubliqueDuDossier;

    // message rejeté parce que la signature du service est fausse
    public event Action<string>? SignatureInvalide;

    // Retourne la réponse, ou null si le message n'est pas parti ou si rien n'arrive avant le délai.
    public async Task<Coop.Reponse?> Envoyer(Func<Task<bool>> publier, Guid id, string service, TimeSpan delai)
    {
        var attente = new TaskCompletionSource<Coop.Reponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_verrou) _enAttente[id.ToString()] = (service, attente);

        try
        {
            if (!await publier()) return null;

            Task premiere = await Task.WhenAny(attente.Task, Task.Delay(delai));
            return premiere == attente.Task ? await attente.Task : null;
        }
        finally
        {
            lock (_verrou) _enAttente.Remove(id.ToString());
        }
    }

    // À appeler pour chaque message reçu. Retourne true si c'était la réponse attendue.
    public bool Recevoir(string json, string monId)
    {
        var r = Coop.LireReponse(json);
        if (r == null || r.A != monId) return false;

        (string Service, TaskCompletionSource<Coop.Reponse> Reponse) demande;
        lock (_verrou)
        {
            if (!_enAttente.TryGetValue(r.Ref, out demande)) return false;
        }

        if (!SignatureValide(json, demande.Service))
        {
            SignatureInvalide?.Invoke(demande.Service);
            return false;
        }

        return demande.Reponse.TrySetResult(r);
    }

    private bool SignatureValide(string json, string service)
    {
        string? cle = _clePublique(service);
        if (cle == null) return false;

        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("from", out var de)
            && string.Equals(de.GetString(), service, StringComparison.OrdinalIgnoreCase)
            && EnvelopeSigner.Verify(document.RootElement, cle);
    }

    private static string? ClePubliqueDuDossier(string service)
    {
        // noms des fichiers du dépôt : SERV-Coop.pub.pem, SERV-Bank.pub.pem
        string nom = service.Equals(Coop.Banque, StringComparison.OrdinalIgnoreCase) ? "SERV-Bank" : "SERV-Coop";
        string chemin = Path.Combine(AppContext.BaseDirectory, "pubkeys", nom + ".pub.pem");
        return File.Exists(chemin) ? File.ReadAllText(chemin) : null;
    }
}
