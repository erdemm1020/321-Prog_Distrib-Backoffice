using System.Net;
using System.Net.Sockets;
using Backoffice;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace MilleMiettes.Tests
{
    // MqttService face à un vrai serveur MQTT lancé sur la machine, sur un port libre
    [TestClass]
    public class MqttServiceTests
    {
        private static readonly TimeSpan Attente = TimeSpan.FromSeconds(20);

        [TestMethod]
        public async Task DeuxApplications_RestentConnecteesEnMemeTemps()
        {
            int port = PortLibre();
            using MqttServer serveur = await LancerServeur(port);
            await using var premiere = Service(port);
            await using var deuxieme = Service(port);

            await premiere.StartAsync();
            await deuxieme.StartAsync();
            await Task.Delay(500);

            Assert.AreEqual(2, (await serveur.GetClientsAsync()).Count);
        }

        [TestMethod]
        public async Task MauvaisMotDePasse_StartAsyncEchoue()
        {
            int port = PortLibre();
            using MqttServer serveur = await LancerServeur(port, refuser: true);
            await using var service = Service(port);

            await Assert.ThrowsAsync<Exception>(() => service.StartAsync());
        }

        [TestMethod]
        public async Task ServeurRedemarre_LesMessagesArriventDeNouveau()
        {
            int port = PortLibre();
            MqttServer serveur = await LancerServeur(port);
            await using var service = Service(port);
            var recu = Ecouter(service);
            await service.StartAsync();

            await serveur.StopAsync();
            serveur.Dispose();
            using MqttServer nouveau = await LancerServeur(port);

            await PublierJusqua(nouveau, recu);
        }

        [TestMethod]
        public async Task ServeurAbsentAuDemarrage_SeConnectePlusTard()
        {
            int port = PortLibre();
            await using var service = Service(port);
            var recu = Ecouter(service);
            await Assert.ThrowsAsync<Exception>(() => service.StartAsync());

            using MqttServer serveur = await LancerServeur(port);

            await PublierJusqua(serveur, recu);
        }

        [TestMethod]
        public async Task ReponseDeLaBanque_ArriveParBankReceived()
        {
            int port = PortLibre();
            using MqttServer serveur = await LancerServeur(port);
            await using var service = Service(port);
            var recu = new TaskCompletionSource<string>();
            service.BankReceived += json => recu.TrySetResult(json);
            await service.StartAsync();

            await PublierJusqua(serveur, recu, Topics.Banque);
        }

        [TestMethod]
        public async Task ApresDispose_PlusDeReconnexion()
        {
            int port = PortLibre();
            var service = Service(port);
            await Assert.ThrowsAsync<Exception>(() => service.StartAsync());
            await service.DisposeAsync();

            using MqttServer serveur = await LancerServeur(port);
            await Task.Delay(TimeSpan.FromSeconds(7));

            Assert.AreEqual(0, (await serveur.GetClientsAsync()).Count);
        }

        [TestMethod]
        public async Task Tentatives_SontDeplusEnPlusEspacees()
        {
            int port = PortLibre();
            using MqttServer serveur = await LancerServeur(port, refuser: true);
            var essais = Compter(serveur);
            await using var service = Service(port);
            await Assert.ThrowsAsync<Exception>(() => service.StartAsync());

            await Task.Delay(TimeSpan.FromSeconds(8.5)); // essais attendus à 0, 1, 3 et 7 s

            DateTime[] t = essais.ToArray();
            Assert.AreEqual(4, t.Length);
            Assert.AreEqual(1, (t[1] - t[0]).TotalSeconds, 0.6);
            Assert.AreEqual(2, (t[2] - t[1]).TotalSeconds, 0.6);
            Assert.AreEqual(4, (t[3] - t[2]).TotalSeconds, 0.6);
        }

        [TestMethod]
        [DataRow(0, 1)]
        [DataRow(1, 2)]
        [DataRow(2, 4)]
        [DataRow(3, 8)]
        [DataRow(4, 16)]
        [DataRow(5, 30)]
        [DataRow(1000, 30)]
        public void DelaiAvantEssai_DoubleJusquAuPlafond(int echecs, int secondes)
        {
            Assert.AreEqual(TimeSpan.FromSeconds(secondes), MqttService.DelaiAvantEssai(echecs));
        }

        [TestMethod]
        public async Task Reessayer_TenteToutDeSuiteEtRepartAUneSeconde()
        {
            int port = PortLibre();
            using MqttServer serveur = await LancerServeur(port, refuser: true);
            var essais = Compter(serveur);
            await using var service = Service(port);
            await Assert.ThrowsAsync<Exception>(() => service.StartAsync());
            await Task.Delay(TimeSpan.FromSeconds(3.5)); // essais à 0, 1, 3 ; le suivant à 7 s

            DateTime clic = DateTime.UtcNow;
            service.Reessayer();
            await Task.Delay(TimeSpan.FromSeconds(2));

            DateTime[] apres = essais.Where(e => e >= clic).ToArray();
            Assert.AreEqual(2, apres.Length); // tout de suite, puis 1 s après
            Assert.IsTrue((apres[0] - clic).TotalSeconds < 0.5, "pas d'essai immédiat");
        }

        [TestMethod]
        public async Task EtatChange_AnnonceLAttentePuisLaConnexion()
        {
            int port = PortLibre();
            await using var service = Service(port);
            var etats = new System.Collections.Concurrent.ConcurrentQueue<TimeSpan?>();
            service.EtatChange += prochain => etats.Enqueue(prochain);
            await Assert.ThrowsAsync<Exception>(() => service.StartAsync());
            await Task.Delay(TimeSpan.FromSeconds(1.5));

            using MqttServer serveur = await LancerServeur(port);
            await Task.Delay(TimeSpan.FromSeconds(3));

            // attente 1 s, essai, attente 2 s, essai, connecté (null)
            CollectionAssert.AreEqual(
                new TimeSpan?[] { TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.Zero, null },
                etats.ToArray());
        }

        // heure de chaque tentative de connexion reçue par le serveur
        private static System.Collections.Concurrent.ConcurrentQueue<DateTime> Compter(MqttServer serveur)
        {
            var essais = new System.Collections.Concurrent.ConcurrentQueue<DateTime>();
            serveur.ValidatingConnectionAsync += _ =>
            {
                essais.Enqueue(DateTime.UtcNow);
                return Task.CompletedTask;
            };
            return essais;
        }

        private static MqttService Service(int port) =>
            new("127.0.0.1", port, "test/heure", "erdem", "321");

        private static TaskCompletionSource<string> Ecouter(MqttService service)
        {
            var recu = new TaskCompletionSource<string>();
            service.CoopReceived += json => recu.TrySetResult(json);
            return recu;
        }

        // publie toutes les 200 ms jusqu'à ce que le service reçoive (il lui faut le temps de revenir)
        private static async Task PublierJusqua(MqttServer serveur, TaskCompletionSource<string> recu, string? topic = null)
        {
            var fin = DateTime.UtcNow + Attente;
            while (!recu.Task.IsCompleted && DateTime.UtcNow < fin)
            {
                var message = new MqttApplicationMessageBuilder().WithTopic(topic ?? Topics.Coop).WithPayload("bonjour").Build();
                await serveur.InjectApplicationMessage(new InjectedMqttApplicationMessage(message) { SenderClientId = "test" });
                await Task.Delay(200);
            }

            Assert.IsTrue(recu.Task.IsCompleted, "Aucun message reçu : pas reconnecté");
        }

        private static async Task<MqttServer> LancerServeur(int port, bool refuser = false)
        {
            var options = new MqttServerOptionsBuilder()
                .WithDefaultEndpoint()
                .WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
                .WithDefaultEndpointPort(port)
                .Build();

            MqttServer serveur = new MqttServerFactory().CreateMqttServer(options);
            if (refuser)
            {
                serveur.ValidatingConnectionAsync += e =>
                {
                    e.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                    return Task.CompletedTask;
                };
            }

            await serveur.StartAsync();
            return serveur;
        }

        private static int PortLibre()
        {
            var ecoute = new TcpListener(IPAddress.Loopback, 0);
            ecoute.Start();
            int port = ((IPEndPoint)ecoute.LocalEndpoint).Port;
            ecoute.Stop();
            return port;
        }
    }
}
