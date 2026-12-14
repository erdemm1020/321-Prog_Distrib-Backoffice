using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Backoffice;

public partial class MainWindow : Window
{

    Business? business;
    MqttService? mqtt;
    bool? dernierOuvert;
    Time? dernierTemps;
    Time? dernierTempsDirect; // dernière heure reçue par MQTT (pas celle sauvegardée)
    Guid? idEnregistrement;   // id de la demande register en attente de réponse
    readonly HashSet<string> statutsEnAttente = new(); // ids des setStatus sans réponse
    DispatcherTimer? verification;

    // La coop dit "erreur" au setStatus si on n'est pas enregistré : on vérifie à intervalle régulier
    const int VerificationSecondes = 60;
    readonly TextBlock[] dayLabels = new TextBlock[7];

    public MainWindow()
    {
        InitializeComponent();
        Horaires.Charger();
        Topics.Charger();
        Serveur.Charger();
        CreerHoraires();
        RemplirPanneaux();

        business = Business.LoadData("COM-0000"); ;

        if (business != null)
        {
            AfficherBusiness();
        }
        else
        {
            Console.WriteLine("Aucun business trouvé.");
        }

        _ = InitMqttAsync();

        verification = new DispatcherTimer { Interval = TimeSpan.FromSeconds(VerificationSecondes) };
        verification.Tick += (_, _) => VerifierEnregistrement();
        verification.Start();
    }

    // retourne false si la connexion au serveur a échoué
    private async Task<bool> InitMqttAsync()
    {
        try
        {
            mqtt = new MqttService(Serveur.Adresse, Serveur.Port, Topics.Heure, Serveur.Utilisateur, Serveur.MotDePasse);

            mqtt.CoopReceived += json =>
                Dispatcher.UIThread.Post(() => OnCoopRecu(json));

            mqtt.TimeReceived += time =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    bool premiere = dernierTempsDirect == null;
                    dernierTempsDirect = time;
                    UnixTimeStamp.Text = time.ToString();
                    AfficherOuverture(time);

                    // premier contrôle dès la première heure reçue
                    if (premiere) VerifierEnregistrement();
                });
            };

            await mqtt.StartAsync();
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"MQTT erreur : {ex.Message}");
            return false;
        }
    }

    protected override async void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        verification?.Stop();
        if (mqtt != null) await mqtt.DisposeAsync();
    }


    private void CreerHoraires()
    {
        for (int i = 0; i < Horaires.Jours.Length; i++)
        {
            dayLabels[i] = new TextBlock
            {
                Foreground = Brushes.Black
            };
            ScheduleList.Children.Add(dayLabels[i]);
        }
        AfficherHoraires();
    }

    private void AfficherHoraires()
    {
        for (int i = 0; i < dayLabels.Length; i++)
            dayLabels[i].Text = $"{Horaires.Jours[i]} : {Horaires.Texte}";
    }

    private void RemplirPanneaux()
    {
        OuvertureBox.Text = Horaires.Ecrire(Horaires.Ouverture);
        PauseDebutBox.Text = Horaires.Ecrire(Horaires.PauseDebut);
        PauseFinBox.Text = Horaires.Ecrire(Horaires.PauseFin);
        FermetureBox.Text = Horaires.Ecrire(Horaires.Fermeture);

        AdresseBox.Text = Serveur.Adresse;
        PortBox.Text = Serveur.Port.ToString();
        UtilisateurBox.Text = Serveur.Utilisateur;
        MotDePasseBox.Text = Serveur.MotDePasse;
        TopicHeureBox.Text = Topics.Heure;
        TopicLogBox.Text = Topics.Log;
        TopicCoopBox.Text = Topics.Coop;
    }

    private void OnClick_SaveHoraires(object? sender, RoutedEventArgs e)
    {
        if (!Horaires.Modifier(OuvertureBox.Text, PauseDebutBox.Text, PauseFinBox.Text, FermetureBox.Text))
        {
            HorairesStatus.Text = "Erreur : format 6:00 et heures dans l'ordre.";
            return;
        }

        try
        {
            Horaires.Enregistrer();
            HorairesStatus.Text = "Horaires enregistrés.";
        }
        catch (Exception ex)
        {
            HorairesStatus.Text = $"Pas enregistré : {ex.Message}";
        }

        RemplirPanneaux();
        AfficherHoraires();

        // changer les horaires n'envoie rien : on repart sans état précédent
        dernierOuvert = null;
        AfficherOuverture(dernierTemps);
    }

    private async void OnClick_SaveTopics(object? sender, RoutedEventArgs e)
    {
        // on vérifie le serveur d'abord : en cas d'erreur, rien ne change
        if (!Serveur.EstValide(AdresseBox.Text, PortBox.Text))
        {
            TopicsStatus.Text = "Erreur : adresse (ex. localhost) ou port (1 à 65535) incorrect.";
            return;
        }

        if (!Topics.Modifier(TopicHeureBox.Text, TopicLogBox.Text, TopicCoopBox.Text))
        {
            TopicsStatus.Text = "Erreur : topics différents, non vides, sans + ni #.";
            return;
        }

        Serveur.Modifier(AdresseBox.Text, PortBox.Text, UtilisateurBox.Text, MotDePasseBox.Text);

        try
        {
            Topics.Enregistrer();
            Serveur.Enregistrer();
            TopicsStatus.Text = "Réglages enregistrés.";
        }
        catch (Exception ex)
        {
            TopicsStatus.Text = $"Pas enregistré : {ex.Message}";
        }

        RemplirPanneaux();

        // reconnexion avec le nouveau serveur et les nouveaux topics, sans rien envoyer
        TopicsButton.IsEnabled = false;
        try
        {
            if (mqtt != null) await mqtt.DisposeAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"MQTT erreur : {ex.Message}");
        }
        dernierOuvert = null;
        bool connecte = await InitMqttAsync();
        TopicsStatus.Text += connecte
            ? $" Connecté à {Serveur.Adresse}:{Serveur.Port}."
            : $" Connexion impossible à {Serveur.Adresse}:{Serveur.Port}, nouvel essai toutes les 5 s.";
        TopicsButton.IsEnabled = true;
    }

    private void AfficherOuverture(Time? time)
    {
        dernierTemps = time;
        int today = time == null ? -1 : Horaires.IndexJour(time.LocalTime);
        for (int i = 0; i < dayLabels.Length; i++)
        {
            dayLabels[i].FontWeight = i == today ? FontWeight.Bold : FontWeight.Normal;
        }

        if (time == null)
        {
            OpenStatus.Text = "";
            return;
        }

        bool ouvert = Horaires.EstOuvert(time.LocalTime);
        OpenStatus.Text = ouvert ? "Ouvert" : "Fermé";
        OpenStatus.Foreground = ouvert ? Brushes.Green : Brushes.Red;

        // log seulement quand l'état change (ouverture ou fermeture)
        if (dernierOuvert != null && dernierOuvert != ouvert)
        {
            _ = EnvoyerLogAsync(time.UnixTimeStamp, $"{business?.Name} is {(ouvert ? "open" : "closed")}");
            _ = EnvoyerStatutAsync(ouvert);
        }
        dernierOuvert = ouvert;
    }

    private async Task EnvoyerLogAsync(long unixTimeStamp, string message)
    {
        string ligne = Logs.Format(unixTimeStamp, "info", business?.Id, message);
        Console.WriteLine(ligne);
        Logs.Save(ligne);

        bool envoye = false;
        try
        {
            if (mqtt != null && business != null)
            {
                // SERV-Log veut une enveloppe v2 signée, pas une ligne de texte
                using var cle = Cles.Charger();
                string enveloppe = Coop.MessageLog(business.Id, "info", message, Guid.NewGuid(),
                    DateTimeOffset.FromUnixTimeSeconds(unixTimeStamp), cle);
                envoye = await mqtt.PublishAsync(Topics.Log, enveloppe);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"MQTT log erreur : {ex.Message}");
        }

        LogStatus.Text = $"{(envoye ? "Message envoyé" : "Message non envoyé")} : {ligne}";
    }

    private void AfficherBusiness()
    {
        BusinessNameText.Text = business?.Name;
        BusinessIdText.Text = $"ID commerce : {business?.Id}";

        ProductNameText.Text = business?.Special.Name;
        ProductPriceText.Text = $"Prix : {business?.Special.Price:0.00} CHF";

        Time? savedTime = Time.LoadTime();
        UnixTimeStamp.Text = savedTime?.ToString() ?? "Aucune date";
        AfficherOuverture(savedTime);

        // Base64 -> image
        string picture = business?.Special.Picture ?? "";
        var bytes = Convert.FromBase64String(picture[(picture.IndexOf(',') + 1)..]);
        ProductImage.Source = new Bitmap(new MemoryStream(bytes));

        string logo = business?.Logo ?? "";
        var bytes2 = Convert.FromBase64String(logo[(logo.IndexOf(',') + 1)..]);
        BusinessImage.Source = new Bitmap(new MemoryStream(bytes2));

    }

    private async void OnClick_Register(object? sender, RoutedEventArgs e)
    {
        await EnregistrerAsync();
    }

    // envoie les données du commerce à la coop (topic Coop), sans rien changer en local
    private async Task EnregistrerAsync()
    {
        if (business == null)
        {
            CoopStatus.Text = "Enregistrement impossible : aucun commerce chargé. Rien envoyé.";
            return;
        }

        RegisterButton.IsEnabled = false;
        try
        {
            var id = Guid.NewGuid();
            using var cle = Cles.Charger();
            string message = Coop.MessageEnregistrement(business, id, DateTimeOffset.UtcNow, cle);

            // on attend la réponse de la coop avant d'envoyer le statut
            idEnregistrement = id;

            bool envoye = mqtt != null && await mqtt.PublishAsync(Topics.Coop, message);
            Console.WriteLine($"[Coop] Enregistrement {(envoye ? "envoyé" : "NON envoyé")} sur {Topics.Coop} ({message.Length / 1024} Ko)");

            if (!envoye) idEnregistrement = null;
            CoopStatus.Text = envoye
                ? $"Enregistrement envoyé ({message.Length / 1024} Ko), attente de la coop..."
                : "Enregistrement non envoyé : MQTT pas connecté";
        }
        catch (Exception ex)
        {
            idEnregistrement = null;
            CoopStatus.Text = $"Enregistrement non envoyé : {ex.Message}";
        }
        finally
        {
            RegisterButton.IsEnabled = true;
        }
    }

    // Contrôle : on envoie le statut actuel. Si la coop répond "erreur", on n'est plus enregistré.
    private void VerifierEnregistrement()
    {
        if (business == null || dernierTempsDirect == null || idEnregistrement != null) return;
        _ = EnvoyerStatutAsync(Horaires.EstOuvert(dernierTempsDirect.LocalTime));
    }

    // message reçu sur le topic coop
    private void OnCoopRecu(string json)
    {
        var r = Coop.LireReponse(json);
        if (r == null || business == null || r.A != business.Id) return;

        if (r.EstReponseDe("register") && idEnregistrement != null && r.Ref == idEnregistrement.ToString())
        {
            idEnregistrement = null;
            if (!r.EstOk)
            {
                CoopStatus.Text = $"Enregistrement refusé par la coop ({r.Statut})";
                return;
            }

            CoopStatus.Text = "Enregistré auprès de la coop.";
            VerifierEnregistrement(); // statut tout de suite
        }
        else if (r.EstReponseDe("setStatus") && statutsEnAttente.Remove(r.Ref))
        {
            // erreur = la coop ne nous connaît pas : on le dit, mais on ne se réenregistre pas tout seul
            CoopStatus.Text = r.EstOk
                ? $"Statut confirmé par la coop : {r.Etat}"
                : "Pas enregistré auprès de la coop : clique S'enregistrer.";
        }
    }

    private async Task EnvoyerStatutAsync(bool ouvert)
    {
        if (business == null) return;

        string etat = ouvert ? "open" : "closed";
        var id = Guid.NewGuid();
        if (statutsEnAttente.Count > 100) statutsEnAttente.Clear(); // réponses jamais venues
        statutsEnAttente.Add(id.ToString());

        bool envoye = false;
        try
        {
            using var cle = Cles.Charger();
            string message = Coop.MessageStatut(business, ouvert, id, DateTimeOffset.UtcNow, cle);
            envoye = mqtt != null && await mqtt.PublishAsync(Topics.Coop, message);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Coop] Statut erreur : {ex.Message}");
        }

        if (!envoye) statutsEnAttente.Remove(id.ToString());
        Console.WriteLine($"[Coop] Statut {etat} {(envoye ? "envoyé" : "NON envoyé")}");
        CoopStatus.Text = envoye ? $"Statut envoyé à la coop : {etat}" : $"Statut non envoyé : {etat}";
    }

    // barre de titre XP : déplacer, réduire, agrandir, fermer
    private void OnPointerPressed_Titre(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnDoubleTapped_Titre(object? sender, TappedEventArgs e) => BasculerTaille();

    private void OnClick_Reduire(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnClick_Agrandir(object? sender, RoutedEventArgs e) => BasculerTaille();

    private void OnClick_Fermer(object? sender, RoutedEventArgs e) => Close();

    private void BasculerTaille() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClick_ExportButton(object? sender, RoutedEventArgs e)
    {
        business?.ExportJson();
        Console.WriteLine("Export button clicked!");
    }
}