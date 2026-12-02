using System;
using SkiaSharp;

namespace Backoffice;

// Réduit les images avant l'envoi MQTT (le serveur refuse les gros messages : PacketTooLarge)
public static class Images
{
    private static readonly int[] Tailles = { 400, 300, 220, 160, 120, 80 };
    private static readonly int[] Qualites = { 80, 65, 50, 35 };

    // Retourne une image JPEG "data:image/jpeg;base64,..." d'au plus octetsMax octets.
    // Si l'image est illisible, elle est renvoyée telle quelle.
    public static string Compacter(string image, int octetsMax = 20 * 1024)
    {
        try
        {
            string base64 = image.Substring(image.IndexOf(',') + 1);
            using var source = SKBitmap.Decode(Convert.FromBase64String(base64));
            if (source == null) return Coop.DataUri(image);

            byte[]? dernier = null;
            foreach (int taille in Tailles)
            {
                foreach (int qualite in Qualites)
                {
                    dernier = EncoderJpeg(source, taille, qualite);
                    if (dernier.Length <= octetsMax)
                        return "data:image/jpeg;base64," + Convert.ToBase64String(dernier);
                }
            }

            // jamais assez petit : on envoie la plus petite version essayée
            return "data:image/jpeg;base64," + Convert.ToBase64String(dernier!);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Image non compactée : {ex.Message}");
            return Coop.DataUri(image);
        }
    }

    private static byte[] EncoderJpeg(SKBitmap source, int tailleMax, int qualite)
    {
        double echelle = Math.Min(1.0, (double)tailleMax / Math.Max(source.Width, source.Height));
        int largeur = Math.Max(1, (int)Math.Round(source.Width * echelle));
        int hauteur = Math.Max(1, (int)Math.Round(source.Height * echelle));

        using var surface = SKSurface.Create(new SKImageInfo(largeur, hauteur, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.White); // JPEG n'a pas de transparence
        using var image = SKImage.FromBitmap(source);
        surface.Canvas.DrawImage(image, new SKRect(0, 0, largeur, hauteur),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        using var final = surface.Snapshot();
        using var donnees = final.Encode(SKEncodedImageFormat.Jpeg, qualite);
        return donnees.ToArray();
    }
}
