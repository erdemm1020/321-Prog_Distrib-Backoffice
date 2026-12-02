using System;
using System.Text.Json;

namespace Backoffice;

// Message d'enregistrement du commerce auprès de la coop
public static class Coop
{
    public const string Destinataire = "SERV-coop";

    private static readonly JsonSerializerOptions Options = new(JsonSer.JsonOptions) { WriteIndented = false };

    public static string MessageEnregistrement(Business commerce, string clePublique, Guid id, DateTimeOffset maintenant)
    {
        var message = new
        {
            v = 1,
            id = id.ToString(),
            from = commerce.Id,
            to = Destinataire,
            ts = maintenant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            type = "command",
            payload = new
            {
                command = "register",
                status = "pending",
                args = new
                {
                    bp = new
                    {
                        commerce.Id,
                        commerce.Name,
                        Logo = DataUri(commerce.Logo),
                        PublicKey = clePublique,
                        Special = new
                        {
                            commerce.Special.Id,
                            commerce.Special.Name,
                            Picture = DataUri(commerce.Special.Picture),
                            // en centimes : 3.25 CHF -> 325
                            Price = (int)Math.Round((decimal)commerce.Special.Price * 100)
                        }
                    }
                }
            }
        };

        return JsonSerializer.Serialize(message, Options);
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
