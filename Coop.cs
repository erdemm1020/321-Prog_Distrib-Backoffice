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

    // true si la coop confirme (status ok) notre demande d'enregistrement : to = notre Id, ref = id envoyé
    public static bool EstReponseEnregistrement(string json, string commerceId, Guid idDemande)
    {
        try
        {
            JsonNode? m = JsonNode.Parse(json);
            JsonNode? payload = m?["payload"];

            string? commande = payload?["command"]?.GetValue<string>();
            return m?["to"]?.GetValue<string>() == commerceId
                && commande != null
                && commande.StartsWith("register", StringComparison.OrdinalIgnoreCase)
                && commande.EndsWith("reply", StringComparison.OrdinalIgnoreCase)
                && string.Equals(payload?["status"]?.GetValue<string>(), "ok", StringComparison.OrdinalIgnoreCase)
                && payload?["ref"]?.GetValue<string>() == idDemande.ToString();
        }
        catch (Exception)
        {
            return false;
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
