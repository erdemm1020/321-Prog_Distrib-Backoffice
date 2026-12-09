using Backoffice;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MilleMiettes.Tests
{
    [TestClass]
    public class ServeurTests
    {
        [TestMethod]
        public void Modifier_AccepteAdresseEtPort()
        {
            Assert.IsTrue(Serveur.Modifier(" mqtt.exemple.ch ", " 8883 "));

            Assert.AreEqual("mqtt.exemple.ch", Serveur.Adresse);
            Assert.AreEqual(8883, Serveur.Port);
        }

        [TestMethod]
        [DataRow(null, "1883")]
        [DataRow("", "1883")]
        [DataRow("mqtt exemple", "1883")]
        [DataRow("mqtt://exemple.ch", "1883")]
        [DataRow("localhost", null)]
        [DataRow("localhost", "abc")]
        [DataRow("localhost", "0")]
        [DataRow("localhost", "65536")]
        public void Modifier_RefuseValeurIncorrecteSansRienChanger(string? adresse, string? port)
        {
            Serveur.Modifier("127.0.0.1", "1883");

            Assert.IsFalse(Serveur.Modifier(adresse, port));

            Assert.AreEqual("127.0.0.1", Serveur.Adresse);
            Assert.AreEqual(1883, Serveur.Port);
        }

        [TestMethod]
        public void Modifier_ChangeLesIdentifiants()
        {
            Assert.IsTrue(Serveur.Modifier("localhost", "1883", " alice ", " mot de passe "));

            Assert.AreEqual("alice", Serveur.Utilisateur);
            Assert.AreEqual(" mot de passe ", Serveur.MotDePasse);
        }

        [TestMethod]
        public void Modifier_AdresseIncorrecteNeChangePasLesIdentifiants()
        {
            Serveur.Modifier("localhost", "1883", "alice", "secret");

            Assert.IsFalse(Serveur.Modifier("mqtt exemple", "1883", "bob", "autre"));

            Assert.AreEqual("alice", Serveur.Utilisateur);
            Assert.AreEqual("secret", Serveur.MotDePasse);
        }

        [TestMethod]
        public void Charger_RelitLesIdentifiantsEtGardeceuxParDefautSiAbsents()
        {
            string avant = JsonSer.dataFolder;
            JsonSer.dataFolder = Directory.CreateTempSubdirectory().FullName;
            try
            {
                Serveur.Modifier("broker.exemple.ch", "1884", "alice", "secret");
                Serveur.Enregistrer();
                Serveur.Modifier("localhost", "1883", "bob", "autre");

                Serveur.Charger();
                Assert.AreEqual("alice", Serveur.Utilisateur);
                Assert.AreEqual("secret", Serveur.MotDePasse);

                // ancien serveur.json, sans identifiants : ceux en mémoire ne changent pas
                File.WriteAllText(Path.Combine(JsonSer.dataFolder, "serveur.json"),
                    "{ \"Adresse\": \"vieux.exemple.ch\", \"Port\": 1885 }");
                Serveur.Charger();

                Assert.AreEqual("vieux.exemple.ch", Serveur.Adresse);
                Assert.AreEqual("alice", Serveur.Utilisateur);
                Assert.AreEqual("secret", Serveur.MotDePasse);
            }
            finally
            {
                Directory.Delete(JsonSer.dataFolder, true);
                JsonSer.dataFolder = avant;
            }
        }

        [TestMethod]
        public void Charger_RelitCeQuiEstEnregistre()
        {
            string avant = JsonSer.dataFolder;
            JsonSer.dataFolder = Directory.CreateTempSubdirectory().FullName;
            try
            {
                Serveur.Modifier("broker.exemple.ch", "1884");
                Serveur.Enregistrer();
                Serveur.Modifier("localhost", "1883");

                Serveur.Charger();

                Assert.AreEqual("broker.exemple.ch", Serveur.Adresse);
                Assert.AreEqual(1884, Serveur.Port);
            }
            finally
            {
                Directory.Delete(JsonSer.dataFolder, true);
                JsonSer.dataFolder = avant;
            }
        }
    }
}
