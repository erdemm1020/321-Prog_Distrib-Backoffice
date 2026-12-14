using System;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Backoffice;

// Message d'enregistrement du commerce auprès de la coop
public static class Coop
{
    public const string Destinataire = "SERV-coop";
    public const string Banque = "SERV-bank";

    private static readonly JsonSerializerOptions Options = new(JsonSer.JsonOptions) { WriteIndented = false };

    // Toutes les enveloppes sont v2 : signées avec la clé privée du commerce (la coop vérifie avec
    // pubkeys/COM-XXXX.pub.pem). La clé publique n'est plus dans le message.
    public static string MessageEnregistrement(Business commerce, Guid id, DateTimeOffset maintenant, RSA cle) =>
        Enveloppe(cle, commerce.Id, Destinataire, "command", id, maintenant, new
        {
            command = "register",
            status = "pending",
            args = new
            {
                bp = new
                {
                    commerce.Id,
                    commerce.Name,
                    Logo = Images.Compacter(commerce.Logo),
                    Special = new
                    {
                        commerce.Special.Id,
                        commerce.Special.Name,
                        Picture = Images.Compacter(commerce.Special.Picture),
                        // en centimes : 3.25 CHF -> 325
                        Price = (int)Math.Round((decimal)commerce.Special.Price * 100)
                    }
                }
            }
        });

    // Dit à la coop si la boutique est ouverte ou fermée (le commerce doit déjà être enregistré)
    public static string MessageStatut(Business commerce, bool ouvert, Guid id, DateTimeOffset maintenant, RSA cle) =>
        Enveloppe(cle, commerce.Id, Destinataire, "command", id, maintenant, new
        {
            command = "setStatus",
            status = "pending",
            args = new { status = ouvert ? "open" : "closed" }
        });

    // Log pour SERV-Log (topic des logs) : niveau info, warn ou error. ts = heure de l'événement.
    public static string MessageLog(string commerceId, string niveau, string texte, Guid id, DateTimeOffset ts, RSA cle) =>
        Enveloppe(cle, commerceId, "*", "log", id, ts, new { level = niveau, text = texte });

    // Livraison de pièces de la spécialité : la coop confirme puis paie quantite x prix
    public static string MessageLivraison(Business commerce, int quantite, Guid id, DateTimeOffset maintenant, RSA cle) =>
        Enveloppe(cle, commerce.Id, Destinataire, "command", id, maintenant, new
        {
            command = "delivery",
            status = "pending",
            args = new { specialty = commerce.Special.Id, quantity = quantite }
        });

    // Demande du solde du compte à la banque
    public static string MessageSolde(string commerceId, Guid id, DateTimeOffset maintenant, RSA cle) =>
        Enveloppe(cle, commerceId, Banque, "command", id, maintenant, new
        {
            command = "getBalance",
            status = "pending"
        });

    // Réponse d'un service : A = destinataire, Commande = ex. registerReply / deliveryReply,
    // Statut = ok ou error, Ref = id de notre demande, Message = explication si erreur
    public record Reponse(string A, string Commande, string Statut, string Ref, string? Message, JsonNode? Args)
    {
        public bool EstOk => Statut.Equals("ok", StringComparison.OrdinalIgnoreCase);

        // args.status (open / closed) des réponses setStatusReply
        public string? Etat => Args?["status"]?.ToString();

        // nombre entier de args (balance, amount, stock), null s'il manque
        public long? Nombre(string nom) =>
            Args?[nom] is JsonValue v && v.TryGetValue(out long n) ? n : null;

        public bool EstReponseDe(string commande) =>
            Commande.StartsWith(commande, StringComparison.OrdinalIgnoreCase)
            && Commande.EndsWith("reply", StringComparison.OrdinalIgnoreCase);
    }

    // Lit une réponse d'un service. Retourne null si le message n'en est pas une (ou si le JSON est cassé).
    public static Reponse? LireReponse(string json)
    {
        try
        {
            JsonNode? m = JsonNode.Parse(json);
            JsonNode? payload = m?["payload"];

            string? a = m?["to"]?.GetValue<string>();
            string? commande = payload?["command"]?.GetValue<string>();
            string? statut = payload?["status"]?.GetValue<string>();
            string? reference = payload?["ref"]?.GetValue<string>();
            if (a == null || commande == null || statut == null || reference == null) return null;

            return new Reponse(a, commande, statut, reference, payload?["message"]?.ToString(), payload?["args"]);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Enveloppe(RSA cle, string from, string to, string type, Guid id, DateTimeOffset ts, object payload)
    {
        var enveloppe = new JsonObject
        {
            ["v"] = 2,
            ["id"] = id.ToString(),
            ["from"] = from,
            ["to"] = to,
            ["ts"] = ts.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            ["type"] = type,
            ["payload"] = JsonSerializer.SerializeToNode(payload, Options)
        };

        EnvelopeSigner.Sign(enveloppe, cle); // ajoute "sig"
        return enveloppe.ToJsonString(Options);
    }

    // Les images sont stockées en base64 seul : on ajoute "data:image/...;base64,"
    public static string DataUri(string image)
    {
        if (image.StartsWith("data:", StringComparison.Ordinal)) return image;

        string type = image switch
        {
            _ when image.StartsWith("iVBOR", StringComparison.Ordinal) => "image/png",
            _ when image.StartsWith("R0lGOD", StringComparison.Ordinal) => "image/gif",
            _ when image.StartsWith("UklGR", StringComparison.Ordinal) => "image/webp",
            _ => "image/jpeg"
        };
        return $"data:{type};base64,{image}";
    }
}
