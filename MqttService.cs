using System;
using System.Threading;
using System.Threading.Tasks;
using MQTTnet;

namespace Backoffice;

public class MqttService : IAsyncDisposable
{
    private readonly IMqttClient _client;
    private readonly string _host;
    private readonly int _port;
    private readonly string _topic;
    private readonly string? _utilisateur;
    private readonly string? _motDePasse;

    // un ID par application ouverte : avec le même ID, le serveur coupe la première
    private readonly string _clientId = $"erdem-{Guid.NewGuid().ToString("N")[..8]}";
    private static readonly TimeSpan DelaiReconnexion = TimeSpan.FromSeconds(5);
    private readonly CancellationTokenSource _arret = new();
    private Task? _surveillance;

    public event Action<Time>? TimeReceived;
    public event Action<string>? CoopReceived;
    public event Action<string>? BankReceived;

    public MqttService(string host, int port, string topic, string? utilisateur = null, string? motDePasse = null)
    {
        _utilisateur = utilisateur;
        _motDePasse = motDePasse;
        _host = host;
        _port = port;
        _topic = topic;
        _client = new MqttClientFactory().CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += OnMessage;
    }

    // Lève une exception si la première connexion échoue.
    // Dans tous les cas, on réessaie ensuite tout seul jusqu'au DisposeAsync.
    public async Task StartAsync()
    {
        try
        {
            await ConnecterAsync();
        }
        finally
        {
            _surveillance ??= SurveillerAsync(_arret.Token);
        }
    }

    private async Task SurveillerAsync(CancellationToken arret)
    {
        try
        {
            while (true)
            {
                await Task.Delay(DelaiReconnexion, arret);
                if (_client.IsConnected) continue;

                try
                {
                    await ConnecterAsync();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MQTT] Reconnexion impossible : {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // arrêt demandé
        }
    }

    private async Task ConnecterAsync()
    {
        var constructeur = new MqttClientOptionsBuilder()
            .WithTcpServer(_host, _port)
            .WithClientId(_clientId);

        // pas de nom d'utilisateur : connexion sans identifiants
        if (!string.IsNullOrEmpty(_utilisateur))
            constructeur.WithCredentials(_utilisateur, _motDePasse ?? "");

        var options = constructeur
            .Build();

        await _client.ConnectAsync(options, _arret.Token);
        Console.WriteLine($"[MQTT] Connecté à {_host}:{_port}");

        try
        {
            // logs d'abord, pour ne rien rater
            foreach (string topic in new[] { Topics.Log, Topics.Coop, Topics.Banque, _topic })
            {
                await _client.SubscribeAsync(topic, cancellationToken: _arret.Token);
                Console.WriteLine($"[MQTT] Abonné au topic {topic}");
            }
        }
        catch
        {
            // connecté mais pas abonné : on coupe, pour que la surveillance recommence
            await _client.DisconnectAsync();
            throw;
        }
    }

    private Task OnMessage(MqttApplicationMessageReceivedEventArgs e)
    {
        string json = e.ApplicationMessage.ConvertPayloadToString();
        Console.WriteLine($"[MQTT] Reçu sur {e.ApplicationMessage.Topic} : {json}");

        // un log n'est pas une heure : on l'enregistre et c'est tout
        if (e.ApplicationMessage.Topic == Topics.Log)
        {
            Logs.Save(Logs.FormaterRecu(json), "recus.log");
            return Task.CompletedTask;
        }

        // réponses de la coop
        if (e.ApplicationMessage.Topic == Topics.Coop)
        {
            CoopReceived?.Invoke(json);
            return Task.CompletedTask;
        }

        // réponses de la banque
        if (e.ApplicationMessage.Topic == Topics.Banque)
        {
            BankReceived?.Invoke(json);
            return Task.CompletedTask;
        }

        if (!Contracts.TryReadTime(json, out Time? time, out string error))
        {
            Console.WriteLine($"[MQTT] Message ignoré : {error}");
            return Task.CompletedTask;
        }

        time!.Save();
        TimeReceived?.Invoke(time);

        return Task.CompletedTask;
    }

    // retourne true si le message est parti
    public async Task<bool> PublishAsync(string topic, string payload)
    {
        if (!_client.IsConnected) return false;

        var message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload)
            .Build();

        var resultat = await _client.PublishAsync(message);
        return resultat.IsSuccess;
    }

    public async ValueTask DisposeAsync()
    {
        _arret.Cancel();
        if (_surveillance != null) await _surveillance;

        if (_client.IsConnected)
            await _client.DisconnectAsync();
        _client.Dispose();
    }
}
