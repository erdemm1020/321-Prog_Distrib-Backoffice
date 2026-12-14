using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Backoffice;

// Livrer des pâtisseries à la coop : envoi, confirmation de la coop, puis vérification du paiement à la banque.
public class Livraisons
{
    private readonly Demandes _demandes;
    private readonly Func<string, string, Task<bool>> _publier; // (topic, message)
    private readonly Func<RSA> _cle;

    public TimeSpan Delai { get; init; } = TimeSpan.FromSeconds(15);          // attente d'une réponse
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(3);           // entre deux contrôles du paiement
    public int EssaisPaiement { get; init; } = 5;

    public Livraisons(Demandes demandes, Func<string, string, Task<bool>> publier, Func<RSA> cle)
    {
        _demandes = demandes;
        _publier = publier;
        _cle = cle;
    }

    // Solde du commerce en centimes (getBalance), null si la banque ne répond pas ou refuse.
    public async Task<(long? Solde, string? Erreur)> DemanderSolde(string commerceId)
    {
        var id = Guid.NewGuid();
        string message;
        using (var cle = _cle())
            message = Coop.MessageSolde(commerceId, id, DateTimeOffset.UtcNow, cle);

        var r = await _demandes.Envoyer(() => _publier(Topics.Banque, message), id, Coop.Banque, Delai);
        if (r == null) return (null, "pas de réponse de la banque");
        if (!r.EstOk) return (null, r.Message ?? "refusé par la banque");

        long? solde = r.Nombre("balance");
        return solde == null ? (null, "réponse de la banque sans solde") : (solde, null);
    }

    // Livre quantite pièces de la spécialité. etape reçoit chaque message à afficher.
    // Retourne le nouveau solde si le paiement est vérifié, sinon null.
    public async Task<long?> Livrer(Business commerce, int quantite, Action<string> etape)
    {
        etape("Demande du solde à la banque...");
        // le solde AVANT la livraison sert à vérifier le paiement après
        var (avant, _) = await DemanderSolde(commerce.Id);

        var id = Guid.NewGuid();
        string message;
        using (var cle = _cle())
            message = Coop.MessageLivraison(commerce, quantite, id, DateTimeOffset.UtcNow, cle);

        etape($"Livraison de {quantite} x {commerce.Special.Name} envoyée, attente de la coop...");
        bool parti = false;
        var r = await _demandes.Envoyer(async () => parti = await _publier(Topics.Coop, message),
            id, Coop.Destinataire, Delai);

        if (r == null)
        {
            etape(parti
                ? "Pas de confirmation de la coop : livraison non confirmée. Vérifie le solde avant de relivrer."
                : "Livraison non envoyée : MQTT pas connecté.");
            return null;
        }
        if (!r.EstOk)
        {
            etape($"Livraison refusée par la coop : {r.Message ?? r.Statut}");
            return null;
        }

        long? montant = r.Nombre("amount");
        if (montant == null)
        {
            etape("Livraison confirmée par la coop, mais sans montant : paiement non vérifiable.");
            return null;
        }

        string confirmee = $"Livraison confirmée ({quantite} pièces, stock coop : {r.Nombre("stock")}).";
        etape($"{confirmee} Attente du paiement de {Chf(montant.Value)}...");

        if (avant == null)
        {
            etape($"{confirmee} Paiement de {Chf(montant.Value)} non vérifiable : solde d'avant inconnu.");
            return null;
        }

        // la coop paie après avoir répondu : on redemande le solde plusieurs fois
        for (int essai = 0; essai < EssaisPaiement; essai++)
        {
            await Task.Delay(Pause);
            var (solde, _) = await DemanderSolde(commerce.Id);
            if (solde != null && solde >= avant + montant)
            {
                etape($"{confirmee} PAYÉ : +{Chf(montant.Value)} (solde {Chf(solde.Value)}).");
                return solde;
            }
        }

        etape($"{confirmee} Paiement de {Chf(montant.Value)} PAS ENCORE REÇU.");
        return null;
    }

    public static string Chf(long centimes) => (centimes / 100m).ToString("0.00", CultureInfo.InvariantCulture) + " CHF";
}
