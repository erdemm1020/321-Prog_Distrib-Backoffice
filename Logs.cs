using System;
using System.IO;
using System.Text.Json.Nodes;

namespace Backoffice;

public static class Logs
{
    private static readonly object Verrou = new();

    // 2026-11-23T10:14:02+01:00 [info] COM-0000 (umddcmid3b/log) message
    public static string Format(long unixTimeStamp, string niveau, string? commerceId, string message)
    {
        string date = DateTimeOffset.FromUnixTimeSeconds(unixTimeStamp)
            .ToOffset(Time.Fuseau).ToString("yyyy-MM-dd'T'HH:mm:sszzz");
        return $"{date} [{niveau}] {commerceId} ({Topics.Log}) {message}";
    }

    // Un log reçu est une enveloppe (voir Coop.MessageLog) : on le met sous la forme de SERV-Log
    //   2026-11-23T09:14:02Z [info] COM-0112 (umddcmid3b/log) texte
    // Si ce n'est pas une enveloppe log, on garde le texte tel quel.
    public static string FormaterRecu(string json)
    {
        try
        {
            JsonNode? m = JsonNode.Parse(json);
            string? ts = m?["ts"]?.GetValue<string>();
            string? de = m?["from"]?.GetValue<string>();
            string? niveau = m?["payload"]?["level"]?.GetValue<string>();
            string? texte = m?["payload"]?["text"]?.GetValue<string>();
            if (ts == null || de == null || niveau == null || texte == null) return json;

            string sig = m?["sig"] == null ? " [non signé]" : "";
            return $"{ts} [{niveau}] {de} ({Topics.Log}){sig} {texte}";
        }
        catch (Exception)
        {
            return json;
        }
    }

    // Ajoute la ligne dans un fichier du dossier Data
    // backoffice.log = logs envoyés, recus.log = logs reçus par MQTT
    public static void Save(string ligne, string fichier = "backoffice.log")
    {
        lock (Verrou)
        {
            Directory.CreateDirectory(JsonSer.dataFolder);
            File.AppendAllText(Path.Combine(JsonSer.dataFolder, fichier), ligne + Environment.NewLine);
        }
    }
}
