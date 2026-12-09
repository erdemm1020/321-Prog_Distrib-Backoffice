using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Copie de shared/Umdd.Security/EnvelopeSigner.cs du dépôt UMDD (branche main), pour signer et
// vérifier exactement comme les services. Ne pas modifier : à recopier si le dépôt change.
namespace Backoffice
{
    /// <summary>
    /// Signature des enveloppes v2 (contrat doc/contracts/envelope.schema.json).
    ///
    /// Ce qui est signé : l'enveloppe entière SAUF le champ "sig", sérialisée en JSON canonique
    /// (RFC 8785, JCS : clés triées, aucun espace, nombres et chaînes sous une forme unique), encodée en UTF-8.
    /// Algorithme : RSA PKCS#1 v1.5 avec SHA-256. "sig" = signature en base64 standard.
    /// </summary>
    public static class EnvelopeSigner
    {
        public const string SignatureField = "sig";

        /// <summary>Octets signés : l'enveloppe sans "sig", en JSON canonique UTF-8.</summary>
        public static byte[] Canonicalize(JsonElement envelope)
        {
            if (envelope.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("L'enveloppe doit être un objet JSON", nameof(envelope));

            var sb = new StringBuilder();
            WriteObject(sb, envelope, skipSignature: true);
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        /// <summary>Signature (base64) de l'enveloppe donnée, son éventuel champ "sig" étant ignoré.</summary>
        public static string Sign(JsonElement envelope, RSA privateKey) =>
            Convert.ToBase64String(privateKey.SignData(Canonicalize(envelope), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        /// <summary>Calcule la signature de l'enveloppe et la place dans son champ "sig".</summary>
        public static JsonObject Sign(JsonObject envelope, RSA privateKey)
        {
            envelope.Remove(SignatureField);
            envelope[SignatureField] = Sign(JsonSerializer.SerializeToElement(envelope), privateKey);
            return envelope;
        }

        /// <summary>Vrai si l'enveloppe porte un "sig" valide pour cette clé publique (PEM).</summary>
        public static bool Verify(JsonElement envelope, string publicKeyPem)
        {
            if (envelope.ValueKind != JsonValueKind.Object
                || !envelope.TryGetProperty(SignatureField, out JsonElement sigElement)
                || sigElement.ValueKind != JsonValueKind.String)
                return false;

            byte[] signature;
            try { signature = Convert.FromBase64String(sigElement.GetString()!); }
            catch (FormatException) { return false; }

            using RSA? key = ImportPublicKey(publicKeyPem);
            if (key is null) return false;

            try
            {
                return key.VerifyData(Canonicalize(envelope), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        /// <summary>Clé publique RSA lue depuis un PEM (SubjectPublicKeyInfo), null si illisible ou pas RSA.</summary>
        public static RSA? ImportPublicKey(string pem)
        {
            var key = RSA.Create();
            try
            {
                key.ImportFromPem(pem);
                return key;
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            {
                key.Dispose();
                return null;
            }
        }

        /// <summary>Clé publique au format PEM (SubjectPublicKeyInfo), comme dans les fichiers du dossier pubkeys.</summary>
        public static string PublicKeyPem(RSA key) => key.ExportSubjectPublicKeyInfoPem();

        // ---- JSON canonique (RFC 8785) ----

        private static void Write(StringBuilder sb, JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object: WriteObject(sb, element, skipSignature: false); break;
                case JsonValueKind.Array:
                    sb.Append('[');
                    bool first = true;
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        Write(sb, item);
                    }
                    sb.Append(']');
                    break;
                case JsonValueKind.String: WriteString(sb, element.GetString()!); break;
                case JsonValueKind.Number: sb.Append(FormatNumber(element.GetDouble())); break;
                case JsonValueKind.True: sb.Append("true"); break;
                case JsonValueKind.False: sb.Append("false"); break;
                default: sb.Append("null"); break;
            }
        }

        // Clés triées par unités UTF-16 (ordre ordinal), comme l'exige la RFC 8785.
        private static void WriteObject(StringBuilder sb, JsonElement element, bool skipSignature)
        {
            sb.Append('{');
            bool first = true;
            foreach (JsonProperty property in element.EnumerateObject()
                .Where(p => !(skipSignature && p.Name == SignatureField))
                .OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                if (!first) sb.Append(',');
                first = false;
                WriteString(sb, property.Name);
                sb.Append(':');
                Write(sb, property.Value);
            }
            sb.Append('}');
        }

        // Seuls " \ et les caractères de contrôle sont échappés ; tout le reste (accents compris) tel quel.
        private static void WriteString(StringBuilder sb, string value)
        {
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>Nombre au format de JavaScript (Number.prototype.toString), exigé par la RFC 8785.</summary>
        internal static string FormatNumber(double value)
        {
            if (!double.IsFinite(value)) throw new ArgumentException("Nombre non fini interdit en JSON canonique");
            if (value == 0) return "0";

            // "R" donne les chiffres significatifs les plus courts (les mêmes qu'en JavaScript) : on les reprend
            // et on les replace selon les règles de JavaScript.
            string r = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
            int exponent = 0;
            int e = r.IndexOfAny(['E', 'e']);
            if (e >= 0)
            {
                exponent = int.Parse(r[(e + 1)..], CultureInfo.InvariantCulture);
                r = r[..e];
            }
            int dot = r.IndexOf('.');
            int integerDigits = dot >= 0 ? dot : r.Length;
            string digits = r.Replace(".", "");
            int leadingZeros = digits.Length - digits.TrimStart('0').Length;
            digits = digits.Trim('0');
            // valeur = 0.digits × 10^n
            int n = integerDigits - leadingZeros + exponent;
            int k = digits.Length;

            string text;
            if (k <= n && n <= 21) text = digits + new string('0', n - k);
            else if (0 < n && n <= 21) text = digits[..n] + "." + digits[n..];
            else if (-6 < n && n <= 0) text = "0." + new string('0', -n) + digits;
            else
            {
                int exp = n - 1;
                string mantissa = k == 1 ? digits : digits[..1] + "." + digits[1..];
                text = mantissa + "e" + (exp >= 0 ? "+" : "-") + Math.Abs(exp).ToString(CultureInfo.InvariantCulture);
            }
            return value < 0 ? "-" + text : text;
        }
    }
}
