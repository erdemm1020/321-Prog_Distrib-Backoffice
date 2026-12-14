using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backoffice;
using Json.Schema;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MilleMiettes.Tests
{
    [TestClass]
    public class MessagesTests
    {
        private static readonly string Contrats = Path.Combine(AppContext.BaseDirectory, "contracts");

        private static readonly EvaluationOptions Options = new() { RequireFormatValidation = true };

        // Ordre : les schémas référencés (image, specialty) avant bp, comme dans SERV-Coop
        private static readonly JsonSchema Image = Charger("image");
        private static readonly JsonSchema Specialty = Charger("specialty");
        private static readonly JsonSchema Bp = Charger("bp");
        private static readonly JsonSchema Envelope = Charger("envelope");
        private static readonly JsonSchema Command = Charger("command");
        private static readonly JsonSchema Log = Charger("log");

        private static readonly DateTimeOffset Maintenant = DateTimeOffset.Parse("2026-12-09T10:00:00Z");

        // bp référence image et specialty par leur $id (relatif "contrat/..."), ce que JsonSchema.Net 7 ne résout pas
        // tout seul : on rend les $id et $ref absolus (test seulement) et on enregistre chaque schéma
        private static JsonSchema Charger(string nom)
        {
            string texte = File.ReadAllText(Path.Combine(Contrats, nom + ".schema.json"))
                .Replace("\"$id\": \"contrat/", "\"$id\": \"https://umdd.test/contrat/")
                .Replace("\"$ref\": \"image\"", "\"$ref\": \"https://umdd.test/contrat/image\"")
                .Replace("\"$ref\": \"specialty\"", "\"$ref\": \"https://umdd.test/contrat/specialty\"");

            JsonSchema schema = JsonSchema.FromText(texte);
            SchemaRegistry.Global.Register(schema);
            return schema;
        }

        private static Business UnCommerce() =>
            new("COM-0112", "DJ Dam's", "/9j/4AAQSkZJRgABAQ==",
                new Product("PROD-1109", "Éclair au chocolat", "/9j/4AAQSkZJRgABAQ==", 3.25f));

        private static bool EstValide(JsonSchema schema, JsonNode? noeud) => schema.Evaluate(noeud, Options).IsValid;

        private static (JsonNode Message, bool SignatureOk) Lire(string json, RSA cle)
        {
            JsonNode message = JsonNode.Parse(json)!;
            using JsonDocument doc = JsonDocument.Parse(json);
            return (message, EnvelopeSigner.Verify(doc.RootElement, cle.ExportSubjectPublicKeyInfoPem()));
        }

        // ---- le port de EnvelopeSigner donne les mêmes résultats que les services ----

        [TestMethod]
        public void ExempleTimeV2_LaSignatureEstValide()
        {
            string json = File.ReadAllText(Path.Combine(Contrats, "samples", "time-v2.json"));
            string cle = File.ReadAllText(Path.Combine(Contrats, "samples", "sample-public.pem"));
            using JsonDocument doc = JsonDocument.Parse(json);

            Assert.IsTrue(EnvelopeSigner.Verify(doc.RootElement, cle));
        }

        [TestMethod]
        public void ExempleTimeV2_ModifieNEstPlusValide()
        {
            JsonNode message = JsonNode.Parse(File.ReadAllText(Path.Combine(Contrats, "samples", "time-v2.json")))!;
            message["payload"]!["timestamp"] = 1;
            string cle = File.ReadAllText(Path.Combine(Contrats, "samples", "sample-public.pem"));
            using JsonDocument doc = JsonDocument.Parse(message.ToJsonString());

            Assert.IsFalse(EnvelopeSigner.Verify(doc.RootElement, cle));
        }

        [TestMethod]
        public void HeureV2SigneeEstAcceptee()
        {
            string json = File.ReadAllText(Path.Combine(Contrats, "samples", "time-v2.json"));

            Assert.IsTrue(Contracts.TryReadTime(json, out Time? time, out string erreur), erreur);
            Assert.AreEqual(1796551369, time!.UnixTimeStamp);
        }

        // ---- messages envoyés ----

        [TestMethod]
        public void Enregistrement_EstUneEnveloppeV2SigneeSansClePublique()
        {
            using RSA cle = RSA.Create(2048);
            Guid id = Guid.NewGuid();

            var (m, signatureOk) = Lire(Coop.MessageEnregistrement(UnCommerce(), id, Maintenant, cle), cle);

            Assert.IsTrue(signatureOk, "signature invalide");
            Assert.AreEqual(2, m["v"]!.GetValue<int>());
            Assert.AreEqual(id.ToString(), m["id"]!.GetValue<string>());
            Assert.AreEqual("COM-0112", m["from"]!.GetValue<string>());
            Assert.AreEqual("SERV-coop", m["to"]!.GetValue<string>());
            Assert.AreEqual("2026-12-09T10:00:00Z", m["ts"]!.GetValue<string>());
            Assert.AreEqual("command", m["type"]!.GetValue<string>());
            Assert.AreEqual("register", m["payload"]!["command"]!.GetValue<string>());
            Assert.AreEqual("pending", m["payload"]!["status"]!.GetValue<string>());

            JsonNode bp = m["payload"]!["args"]!["bp"]!;
            Assert.IsNull(bp["PublicKey"], "la clé publique est dans pubkeys, plus dans le message");
            Assert.AreEqual(325, bp["Special"]!["Price"]!.GetValue<int>());

            Assert.IsTrue(EstValide(Envelope, m), "enveloppe");
            Assert.IsTrue(EstValide(Command, m["payload"]), "command");
            Assert.IsTrue(EstValide(Bp, bp), "bp");
        }

        [TestMethod]
        public void Enregistrement_ModifieApresSignatureEstRefuse()
        {
            using RSA cle = RSA.Create(2048);
            JsonNode m = JsonNode.Parse(Coop.MessageEnregistrement(UnCommerce(), Guid.NewGuid(), Maintenant, cle))!;
            m["payload"]!["args"]!["bp"]!["Name"] = "Autre nom";
            using JsonDocument doc = JsonDocument.Parse(m.ToJsonString());

            Assert.IsFalse(EnvelopeSigner.Verify(doc.RootElement, cle.ExportSubjectPublicKeyInfoPem()));
        }

        [TestMethod]
        public void SignatureAvecUneAutreCleEstRefusee()
        {
            using RSA cle = RSA.Create(2048);
            using RSA autre = RSA.Create(2048);

            var (_, signatureOk) = Lire(Coop.MessageEnregistrement(UnCommerce(), Guid.NewGuid(), Maintenant, cle), autre);

            Assert.IsFalse(signatureOk);
        }

        [DataTestMethod]
        [DataRow(true, "open")]
        [DataRow(false, "closed")]
        public void Statut_EstUneCommandeSetStatusSignee(bool ouvert, string attendu)
        {
            using RSA cle = RSA.Create(2048);

            var (m, signatureOk) = Lire(Coop.MessageStatut(UnCommerce(), ouvert, Guid.NewGuid(), Maintenant, cle), cle);

            Assert.IsTrue(signatureOk);
            Assert.AreEqual("setStatus", m["payload"]!["command"]!.GetValue<string>());
            Assert.AreEqual("pending", m["payload"]!["status"]!.GetValue<string>());
            Assert.AreEqual(attendu, m["payload"]!["args"]!["status"]!.GetValue<string>());
            Assert.AreEqual("SERV-coop", m["to"]!.GetValue<string>());
            Assert.IsTrue(EstValide(Envelope, m));
            Assert.IsTrue(EstValide(Command, m["payload"]));
        }

        [TestMethod]
        public void Livraison_EstUneCommandeDeliverySignee()
        {
            using RSA cle = RSA.Create(2048);

            var (m, signatureOk) = Lire(Coop.MessageLivraison(UnCommerce(), 12, Guid.NewGuid(), Maintenant, cle), cle);

            Assert.IsTrue(signatureOk);
            Assert.AreEqual("SERV-coop", m["to"]!.GetValue<string>());
            Assert.AreEqual("delivery", m["payload"]!["command"]!.GetValue<string>());
            Assert.AreEqual("PROD-1109", m["payload"]!["args"]!["specialty"]!.GetValue<string>());
            Assert.AreEqual(12, m["payload"]!["args"]!["quantity"]!.GetValue<int>());
            Assert.IsTrue(EstValide(Envelope, m));
            Assert.IsTrue(EstValide(Command, m["payload"]));
        }

        [TestMethod]
        public void Solde_EstUneCommandeGetBalanceSignee()
        {
            using RSA cle = RSA.Create(2048);

            var (m, signatureOk) = Lire(Coop.MessageSolde("COM-0112", Guid.NewGuid(), Maintenant, cle), cle);

            Assert.IsTrue(signatureOk);
            Assert.AreEqual("SERV-bank", m["to"]!.GetValue<string>());
            Assert.AreEqual("getBalance", m["payload"]!["command"]!.GetValue<string>());
            Assert.AreEqual("pending", m["payload"]!["status"]!.GetValue<string>());
            Assert.IsTrue(EstValide(Envelope, m));
            Assert.IsTrue(EstValide(Command, m["payload"]));
        }

        [TestMethod]
        public void Log_EstUneEnveloppeLogSignee()
        {
            using RSA cle = RSA.Create(2048);
            var ts = DateTimeOffset.Parse("2026-12-09T08:30:00Z");

            var (m, signatureOk) = Lire(Coop.MessageLog("COM-0112", "info", "DJ Dam's is open", Guid.NewGuid(), ts, cle), cle);

            Assert.IsTrue(signatureOk);
            Assert.AreEqual(2, m["v"]!.GetValue<int>());
            Assert.AreEqual("log", m["type"]!.GetValue<string>());
            Assert.AreEqual("COM-0112", m["from"]!.GetValue<string>());
            Assert.AreEqual("*", m["to"]!.GetValue<string>());
            Assert.AreEqual("2026-12-09T08:30:00Z", m["ts"]!.GetValue<string>());
            Assert.AreEqual("DJ Dam's is open", m["payload"]!["text"]!.GetValue<string>());
            Assert.IsTrue(EstValide(Envelope, m), "enveloppe");
            Assert.IsTrue(EstValide(Log, m["payload"]), "log (payload avec exactement level et text)");
        }

        [TestMethod]
        public void LogRecu_EstFormateCommeSERVLog()
        {
            using RSA cle = RSA.Create(2048);
            string json = Coop.MessageLog("COM-0112", "warn", "four à 260 °C", Guid.NewGuid(), Maintenant, cle);

            string ligne = Logs.FormaterRecu(json);

            Assert.AreEqual($"2026-12-09T10:00:00Z [warn] COM-0112 ({Topics.Log}) four à 260 °C", ligne);
            Assert.AreEqual("pas du json", Logs.FormaterRecu("pas du json"));
        }
    }
}
