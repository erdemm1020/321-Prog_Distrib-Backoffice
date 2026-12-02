using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Backoffice;

// Message d'enregistrement du commerce auprès de la coop
public static class Coop
{
    public const string Destinataire = "SERV-coop";

    private static readonly JsonSerializerOptions Options = new(JsonSer.JsonOptions) { WriteIndented = false };

    public static string MessageEnregistrement(Business commerce, string clePublique, Guid id, DateTimeOffset maintenant) =>
        Enveloppe(commerce.Id, id, maintenant, new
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
                    PublicKey = clePublique,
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
    public static string MessageStatut(Business commerce, bool ouvert, Guid id, DateTimeOffset maintenant) =>
        Enveloppe(commerce.Id, id, maintenant, new
        {
            command = "setStatus",
            status = "pending",
            args = new { status = ouvert ? "open" : "closed" }
        });

    // Réponse de la coop : à = destinataire, commande = ex. registerReply / setStatusReply,
    // statut = ok ou error, ref = id de notre demande, etat = args.status (open / closed)
    public record Reponse(string A, string Commande, string Statut, string Ref, string? Etat)
    {
        public bool EstOk => Statut.Equals("ok", StringComparison.OrdinalIgnoreCase);

        public bool EstReponseDe(string commande) =>
            Commande.StartsWith(commande, StringComparison.OrdinalIgnoreCase)
            && Commande.EndsWith("reply", StringComparison.OrdinalIgnoreCase);
    }

    // Lit une réponse de la coop. Retourne null si le message n'en est pas une (ou si le JSON est cassé).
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

            return new Reponse(a, commande, statut, reference, payload?["args"]?["status"]?.GetValue<string>());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Enveloppe(string from, Guid id, DateTimeOffset maintenant, object payload) =>
        JsonSerializer.Serialize(new
        {
            v = 1,
            id = id.ToString(),
            from,
            to = Destinataire,
            ts = maintenant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            type = "command",
            payload
        }, Options);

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
