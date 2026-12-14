using System;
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

    public async Task StartAsync()
    {
        var constructeur = new MqttClientOptionsBuilder()
            .WithTcpServer(_host, _port)
            .WithClientId("erdem");

        // pas de nom d'utilisateur : connexion sans identifiants
        if (!string.IsNullOrEmpty(_utilisateur))
            constructeur.WithCredentials(_utilisateur, _motDePasse ?? "");

        var options = constructeur
            .Build();

        await _client.ConnectAsync(options);
        Console.WriteLine($"[MQTT] Connecté à {_host}:{_port}");

        // logs d'abord, pour ne rien rater
        await _client.SubscribeAsync(Topics.Log);
        Console.WriteLine($"[MQTT] Abonné au topic {Topics.Log}");

        await _client.SubscribeAsync(Topics.Coop);
        Console.WriteLine($"[MQTT] Abonné au topic {Topics.Coop}");

        await _client.SubscribeAsync(Topics.Banque);
        Console.WriteLine($"[MQTT] Abonné au topic {Topics.Banque}");

        await _client.SubscribeAsync(_topic);
        Console.WriteLine($"[MQTT] Abonné au topic {_topic}");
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
        if (_client.IsConnected)
            await _client.DisconnectAsync();
        _client.Dispose();
    }
}
