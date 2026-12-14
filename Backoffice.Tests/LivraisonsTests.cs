using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Backoffice;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MilleMiettes.Tests
{
    [TestClass]
    public class LivraisonsTests
    {
        private static Business UnCommerce() =>
            new("COM-0112", "DJ Dam's", "/9j/4AAQSkZJRgABAQ==",
                new Product("PROD-1109", "Éclair au chocolat", "/9j/4AAQSkZJRgABAQ==", 3.25f));

        // fausse coop + fausse banque : répondent avec des enveloppes signées
        private sealed class Services : IDisposable
        {
            public readonly RSA CleCommerce = RSA.Create(2048);
            public readonly RSA CleCoop = RSA.Create(2048);
            public readonly RSA CleBanque = RSA.Create(2048);
            public readonly List<string> Commandes = new();
            public readonly List<string> Etapes = new();

            public long Solde = 10000;
            public bool Paie = true;
            public bool Refuse;
            public bool MauvaiseSignature;
            public bool Connecte = true;
            public long Prix = 325; // prix enregistré chez la coop, en centimes

            public readonly Livraisons Livraisons;
            private readonly Demandes _demandes;

            public Services()
            {
                _demandes = new Demandes(service => service == Coop.Banque
                    ? CleBanque.ExportSubjectPublicKeyInfoPem()
                    : CleCoop.ExportSubjectPublicKeyInfoPem());

                Livraisons = new Livraisons(_demandes, Publier, CopieCle)
                {
                    Delai = TimeSpan.FromMilliseconds(200),
                    Pause = TimeSpan.FromMilliseconds(10),
                    EssaisPaiement = 3
                };
            }

            private RSA CopieCle()
            {
                var copie = RSA.Create();
                copie.ImportFromPem(CleCommerce.ExportPkcs8PrivateKeyPem());
                return copie;
            }

            private Task<bool> Publier(string topic, string message)
            {
                if (!Connecte) return Task.FromResult(false);

                JsonNode m = JsonNode.Parse(message)!;
                string commande = m["payload"]!["command"]!.GetValue<string>();
                Commandes.Add(commande);

                if (commande == "getBalance")
                {
                    Repondre(m, Coop.Banque, CleBanque, "ok", new JsonObject { ["id"] = "COM-0112", ["balance"] = Solde });
                }
                else if (Refuse)
                {
                    Repondre(m, Coop.Destinataire, CleCoop, "error", null, "pas une BP enregistrée");
                }
                else if (commande == "register")
                {
                    Prix = m["payload"]!["args"]!["bp"]!["Special"]!["Price"]!.GetValue<int>();
                    Repondre(m, Coop.Destinataire, CleCoop, "ok", null);
                }
                else
                {
                    int quantite = m["payload"]!["args"]!["quantity"]!.GetValue<int>();
                    long montant = quantite * Prix;
                    Repondre(m, Coop.Destinataire, MauvaiseSignature ? CleBanque : CleCoop, "ok",
                        new JsonObject { ["quantity"] = quantite, ["stock"] = quantite, ["amount"] = montant });
                    if (Paie) Solde += montant;
                }
                return Task.FromResult(true);
            }

            private void Repondre(JsonNode demande, string de, RSA cle, string statut, JsonObject? args, string? message = null)
            {
                var payload = new JsonObject
                {
                    ["command"] = demande["payload"]!["command"]!.GetValue<string>() + "Reply",
                    ["status"] = statut,
                    ["ref"] = demande["id"]!.GetValue<string>()
                };
                if (args != null) payload["args"] = args;
                if (message != null) payload["message"] = message;

                var enveloppe = new JsonObject
                {
                    ["v"] = 2,
                    ["id"] = Guid.NewGuid().ToString(),
                    ["from"] = de,
                    ["to"] = "COM-0112",
                    ["ts"] = "2026-12-14T10:00:00Z",
                    ["type"] = "command",
                    ["payload"] = payload
                };
                EnvelopeSigner.Sign(enveloppe, cle);
                _demandes.Recevoir(enveloppe.ToJsonString(), "COM-0112");
            }

            public Task<long?> Livrer(int quantite) => Livraisons.Livrer(UnCommerce(), quantite, Etapes.Add);

            public void Dispose()
            {
                CleCommerce.Dispose();
                CleCoop.Dispose();
                CleBanque.Dispose();
            }
        }

        [TestMethod]
        [DataRow("2.50", 250L)]
        [DataRow(" 2,50 ", 250L)]
        [DataRow("3", 300L)]
        [DataRow("10000", 1000000L)]
        public void LirePrix_AccepteUnPrixEnFrancs(string texte, long attendu)
        {
            Assert.IsTrue(Livraisons.LirePrix(texte, out long centimes));
            Assert.AreEqual(attendu, centimes);
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("")]
        [DataRow("abc")]
        [DataRow("0")]
        [DataRow("-1")]
        [DataRow("1.555")]
        [DataRow("10000.01")]
        [DataRow("1'000")]
        public void LirePrix_RefuseUnPrixIncorrect(string? texte)
        {
            Assert.IsFalse(Livraisons.LirePrix(texte, out _));
        }

        [TestMethod]
        public async Task ChangerPrix_LaCoopPaieEnsuiteAuNouveauPrix()
        {
            using var s = new Services();
            Business commerce = UnCommerce();

            Assert.IsTrue(await s.Livraisons.ChangerPrix(commerce, 500, s.Etapes.Add));
            long? solde = await s.Livraisons.Livrer(commerce, 10, s.Etapes.Add);

            Assert.AreEqual(5.00f, commerce.Special.Price);
            Assert.AreEqual(15000L, solde);
        }

        [TestMethod]
        public async Task ChangerPrix_RefuseParLaCoopGardeLAncienPrix()
        {
            using var s = new Services { Refuse = true };
            Business commerce = UnCommerce();

            Assert.IsFalse(await s.Livraisons.ChangerPrix(commerce, 500, s.Etapes.Add));

            Assert.AreEqual(3.25f, commerce.Special.Price);
            Assert.AreEqual("Prix refusé par la coop : pas une BP enregistrée", s.Etapes[^1]);
        }

        [TestMethod]
        public async Task ChangerPrix_SansConnexionGardeLAncienPrix()
        {
            using var s = new Services { Connecte = false };
            Business commerce = UnCommerce();

            Assert.IsFalse(await s.Livraisons.ChangerPrix(commerce, 500, s.Etapes.Add));

            Assert.AreEqual(3.25f, commerce.Special.Price);
            StringAssert.Contains(s.Etapes[^1], "Prix non changé");
        }

        [TestMethod]
        public async Task Solde_EstLuDansLaReponseDeLaBanque()
        {
            using var s = new Services();

            var (solde, erreur) = await s.Livraisons.DemanderSolde("COM-0112");

            Assert.AreEqual(10000L, solde, erreur);
        }

        [TestMethod]
        public async Task Livraison_ConfirmeeEtPayee()
        {
            using var s = new Services();

            long? solde = await s.Livrer(10);

            Assert.AreEqual(13250L, solde);
            CollectionAssert.AreEqual(new[] { "getBalance", "delivery", "getBalance" }, s.Commandes);
            StringAssert.Contains(s.Etapes[^1], "PAYÉ : +32.50 CHF (solde 132.50 CHF)");
        }

        [TestMethod]
        public async Task Livraison_SansPaiementEstSignalee()
        {
            using var s = new Services { Paie = false };

            Assert.IsNull(await s.Livrer(10));
            StringAssert.Contains(s.Etapes[^1], "PAS ENCORE REÇU");
        }

        [TestMethod]
        public async Task Livraison_RefuseeAfficheLeMessageDeLaCoop()
        {
            using var s = new Services { Refuse = true };

            Assert.IsNull(await s.Livrer(10));
            Assert.AreEqual("Livraison refusée par la coop : pas une BP enregistrée", s.Etapes[^1]);
        }

        [TestMethod]
        public async Task Livraison_ReponseMalSigneeNEstPasUneConfirmation()
        {
            using var s = new Services { MauvaiseSignature = true };

            Assert.IsNull(await s.Livrer(10));
            StringAssert.Contains(s.Etapes[^1], "Pas de confirmation de la coop");
        }

        [TestMethod]
        public async Task Livraison_SansConnexionNEstPasEnvoyee()
        {
            using var s = new Services { Connecte = false };

            Assert.IsNull(await s.Livrer(10));
            Assert.AreEqual("Livraison non envoyée : MQTT pas connecté.", s.Etapes[^1]);
        }
    }
}
