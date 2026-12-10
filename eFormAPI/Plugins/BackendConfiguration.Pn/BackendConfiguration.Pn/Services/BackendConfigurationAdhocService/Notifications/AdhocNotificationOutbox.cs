#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Access;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// The push outbox (spec §15, decision J10): one Pending AdhocNotifications row per recipient site, written in the
/// trigger's transaction and sent by the service plugin's AdhocNotificationJob. Title and body are rendered here, in
/// the recipient's language: a missing language is Danish, a language without push texts is English.
/// </summary>
public static class AdhocNotificationOutbox
{
    public const string Danish = "da";
    public const string English = "en";

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>The push bodies hold no words, so they are the same in every language.</summary>
    private const string TaskBody = "{title} · Adhoc";
    private const string AdhocBody = "Adhoc";

    /// <summary>
    /// The title templates of one language; {actor} and {title} are filled in by <see cref="Render"/>.
    /// </summary>
    private sealed record PushTexts(string Assigned, string Resent, string CompletedToCreator, string NoName);

    /// <summary>
    /// Push titles per language: Danish (the source), English, and every SDK site language the plugin has a web locale
    /// for, keyed by the SDK code (Languages.LanguageCode). tr-TR has no plugin locale and gets English.
    /// </summary>
    private static readonly Dictionary<string, PushTexts> TextsByLanguage = new(StringComparer.OrdinalIgnoreCase)
    {
        [Danish] = new("{actor} har givet dig en opgave", "Opgaven er sendt igen", "{actor} har udført {title}",
            "En kollega"),
        [English] = new("{actor} gave you a task", "The task was sent again", "{actor} completed {title}",
            "A colleague"),
        ["de-DE"] = new("{actor} hat Ihnen eine Aufgabe zugewiesen", "Die Aufgabe wurde erneut gesendet",
            "{actor} hat {title} erledigt", "Ein Kollege"),
        ["uk-UA"] = new("{actor} доручив(ла) вам завдання", "Завдання надіслано повторно",
            "{actor} виконав(ла) {title}", "Колега"),
        ["pl-PL"] = new("{actor} przydzielił(a) ci zadanie", "Zadanie wysłano ponownie",
            "{actor} wykonał(a) {title}", "Współpracownik"),
        ["no-NO"] = new("{actor} har gitt deg en oppgave", "Oppgaven er sendt igjen", "{actor} har utført {title}",
            "En kollega"),
        ["sv-SE"] = new("{actor} har gett dig en uppgift", "Uppgiften har skickats igen", "{actor} har utfört {title}",
            "En kollega"),
        ["es-ES"] = new("{actor} te ha asignado una tarea", "La tarea se ha enviado de nuevo",
            "{actor} ha realizado {title}", "Un compañero"),
        ["fr-FR"] = new("{actor} vous a confié une tâche", "La tâche a été renvoyée", "{actor} a terminé {title}",
            "Un collègue"),
        ["it-IT"] = new("{actor} ti ha assegnato un compito", "Il compito è stato inviato di nuovo",
            "{actor} ha completato {title}", "Un collega"),
        ["nl-NL"] = new("{actor} heeft je een taak gegeven", "De taak is opnieuw verzonden",
            "{actor} heeft {title} uitgevoerd", "Een collega"),
        ["pt-BR"] = new("{actor} atribuiu uma tarefa a você", "A tarefa foi reenviada", "{actor} concluiu {title}",
            "Um colega"),
        ["pt-PT"] = new("{actor} atribuiu-lhe uma tarefa", "A tarefa foi reenviada", "{actor} concluiu {title}",
            "Um colega"),
        ["fi-FI"] = new("{actor} antoi sinulle tehtävän", "Tehtävä lähetettiin uudelleen",
            "{actor} suoritti tehtävän {title}", "Työkaveri"),
        ["et-ET"] = new("{actor} andis sulle ülesande", "Ülesanne saadeti uuesti", "{actor} tegi ülesande {title} ära",
            "Kolleeg"),
        ["lv-LV"] = new("{actor} jums piešķīra uzdevumu", "Uzdevums nosūtīts vēlreiz", "{actor} izpildīja {title}",
            "Kolēģis"),
        ["lt-LT"] = new("{actor} jums skyrė užduotį", "Užduotis išsiųsta pakartotinai", "{actor} atliko {title}",
            "Kolega"),
        ["ro-RO"] = new("{actor} ți-a atribuit o sarcină", "Sarcina a fost retrimisă", "{actor} a finalizat {title}",
            "Un coleg"),
        ["bg-BG"] = new("{actor} ви възложи задача", "Задачата е изпратена отново", "{actor} изпълни {title}",
            "Колега"),
        ["sk-SK"] = new("{actor} vám pridelil(a) úlohu", "Úloha bola znova odoslaná", "{actor} dokončil(a) {title}",
            "Kolega"),
        ["sl-SL"] = new("{actor} vam je dodelil/a nalogo", "Naloga je bila ponovno poslana",
            "{actor} je opravil/a {title}", "Sodelavec"),
        ["is-IS"] = new("{actor} úthlutaði þér verkefni", "Verkefnið var sent aftur", "{actor} lauk {title}",
            "Samstarfsmaður"),
        ["cs-CZ"] = new("{actor} vám přidělil(a) úkol", "Úkol byl znovu odeslán", "{actor} dokončil(a) {title}",
            "Kolega"),
        ["hr-HR"] = new("{actor} vam je dodijelio/la zadatak", "Zadatak je ponovno poslan",
            "{actor} je izvršio/la {title}", "Kolega"),
        ["el-GR"] = new("{actor} σας ανέθεσε μια εργασία", "Η εργασία στάλθηκε ξανά", "{actor} ολοκλήρωσε {title}",
            "Ένας συνάδελφος"),
        ["hu-HU"] = new("{actor} feladatot adott Önnek", "A feladat újra ki lett küldve", "{actor} elvégezte: {title}",
            "Egy kolléga"),
    };

    /// <summary>The languages that have push texts: "da", "en" and 24 SDK codes such as "de-DE".</summary>
    public static IReadOnlyList<string> SupportedLanguages { get; } = TextsByLanguage.Keys.ToList();

    /// <summary>
    /// Queues one Pending push per site in <paramref name="recipientSiteIds"/>, skipping the actor's own sites and
    /// keys that already exist (removed rows included: the unique index covers them). A no-op while
    /// <see cref="AdhocSettings.IsDispatchPushEnabledAsync"/> is false, so no backlog builds up while push is off.
    /// </summary>
    /// <param name="languages">
    /// Looks up the SDK language codes of the recipient sites (a missing site is Danish); only called when there is
    /// something to queue, so a tenant with push off never asks the SDK.
    /// </param>
    public static async Task EnqueueAsync(BackendConfigurationPnDbContext db, AdhocAccess access,
        AdhocNotificationType type, AdhocTaskEntity task, int eventId, IEnumerable<int> recipientSiteIds,
        DateTime nowUtc, Func<IReadOnlyCollection<int>, Task<Dictionary<int, string>>>? languages = null)
    {
        var sites = Recipients(access, recipientSiteIds);
        if (sites.Count == 0 || !await AdhocSettings.IsDispatchPushEnabledAsync(db))
        {
            return;
        }

        var languageBySite = languages == null ? null : await languages(sites);
        var keys = sites.ToDictionary(site => DedupeKey(type, task.Id, site, eventId));
        var keyList = keys.Keys.ToList();
        var existing = (await db.AdhocNotifications.AsNoTracking()
                .Where(n => keyList.Contains(n.DedupeKey))
                .Select(n => n.DedupeKey)
                .ToListAsync())
            .ToHashSet();

        foreach (var (key, site) in keys.Where(k => !existing.Contains(k.Key)))
        {
            var (title, body) = Render(type, access.Actor.Name, task.Title,
                languageBySite?.GetValueOrDefault(site));
            await new AdhocNotification
            {
                Type = type,
                AdhocTaskId = task.Id,
                RecipientSiteId = site,
                Channel = AdhocNotificationChannel.Push,
                PayloadJson = JsonSerializer.Serialize(new { title, body }, PayloadJson),
                Status = AdhocNotificationStatus.Pending,
                Attempts = 0,
                NextAttemptAt = nowUtc,
                DedupeKey = key,
            }.Create(db);
        }
    }

    /// <summary>
    /// The live, distinct recipient sites minus the actor's own (J10: nobody is notified of their own action).
    /// </summary>
    private static List<int> Recipients(AdhocAccess access, IEnumerable<int> recipientSiteIds) =>
        recipientSiteIds.Where(site => site > 0 && !access.IsOwnSite(site)).Distinct().Order().ToList();

    /// <summary>
    /// The entry of <see cref="SupportedLanguages"/> for an SDK language code: missing or "da…" = Danish (today's
    /// rule), a supported code matched in full and case-insensitively (pt-BR is not pt-PT), anything else English.
    /// </summary>
    internal static string ResolveLanguage(string? languageCode)
    {
        if (string.IsNullOrEmpty(languageCode) || languageCode.StartsWith(Danish, StringComparison.OrdinalIgnoreCase))
        {
            return Danish;
        }

        return SupportedLanguages.FirstOrDefault(code =>
            string.Equals(code, languageCode, StringComparison.OrdinalIgnoreCase)) ?? English;
    }

    /// <summary>The J10 texts in the language <see cref="ResolveLanguage"/> picks for <paramref name="languageCode"/>.</summary>
    public static (string Title, string Body) Render(AdhocNotificationType type, string actorName, string taskTitle,
        string? languageCode = null)
    {
        var texts = TextsByLanguage[ResolveLanguage(languageCode)];
        var (title, body) = type switch
        {
            AdhocNotificationType.Assigned => (texts.Assigned, TaskBody),
            AdhocNotificationType.Resent => (texts.Resent, TaskBody),
            AdhocNotificationType.CompletedToCreator => (texts.CompletedToCreator, AdhocBody),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No push text for this notification type."),
        };

        var actor = string.IsNullOrWhiteSpace(actorName) ? texts.NoName : actorName.Trim();
        return (Fill(title), Fill(body));

        string Fill(string text) => text.Replace("{actor}", actor).Replace("{title}", taskTitle);
    }

    /// <summary>§15: {type}:{taskId}:{recipient}:{eventId}, the recipient as "s{siteId}".</summary>
    public static string DedupeKey(AdhocNotificationType type, int taskId, int siteId, int eventId) =>
        $"{(int)type}:{taskId}:s{siteId}:{eventId}";
}
