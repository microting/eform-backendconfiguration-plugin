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
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

/// <summary>
/// One recipient of a trigger: a push to <paramref name="SiteId"/>'s Adhoc app, or an e-mail to
/// <paramref name="Email"/> (the leader's address; <paramref name="UserId"/> the matching web user, if any), sent at
/// once or, with <paramref name="Summary"/>, held for the daily summary.
/// </summary>
public sealed record AdhocRecipient(int SiteId, AdhocNotificationChannel Channel, string? Email = null,
    int? UserId = null, bool Summary = false);

/// <summary>
/// The push outbox (spec §15, decision J10): one Pending AdhocNotifications row per recipient site, written in the
/// trigger's transaction and sent by the service plugin's AdhocNotificationJob. Title and body are rendered here, in
/// the recipient's language: a missing language is Danish, a language without push texts is English.
/// </summary>
public static class AdhocNotificationOutbox
{
    public const string Danish = "da";
    public const string English = "en";

    /// <summary>DeviceTokens.AppId of the Adhoc app: Adhoc pushes go only to these tokens.</summary>
    public const string AdhocAppId = "adhoc";

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>The push bodies hold no words, so they are the same in every language.</summary>
    private const string TaskBody = "{title} · Adhoc";
    private const string AdhocBody = "Adhoc";

    /// <summary>
    /// The texts of one language; {actor}, {title} and {n} are filled in by <see cref="Render"/>,
    /// <see cref="RenderSubmittedEmail"/> and the service (the summary count).
    /// </summary>
    /// <param name="SubmittedEmailLine">The second paragraph of the per-event leader e-mail.</param>
    /// <param name="SummarySubject">The daily summary subject; keeps {n} for the service.</param>
    /// <param name="SummaryLine">One task in the daily summary.</param>
    private sealed record PushTexts(string Assigned, string Resent, string CompletedToCreator, string NoName,
        string SubmittedToLeaders, string Comment, string SubmittedEmailLine, string SummarySubject,
        string SummaryLine);

    /// <summary>
    /// Push titles per language: Danish (the source), English, and every SDK site language the plugin has a web locale
    /// for, keyed by the SDK code (Languages.LanguageCode). tr-TR has no plugin locale and gets English.
    /// </summary>
    private static readonly Dictionary<string, PushTexts> TextsByLanguage = new(StringComparer.OrdinalIgnoreCase)
    {
        [Danish] = new("{actor} har givet dig en opgave", "Opgaven er sendt igen", "{actor} har udført {title}",
            "En kollega",
            "{actor} har sendt en opgave ind", "{actor} kommenterede {title}",
            "Opgaven venter i Adhoc under \"Til fordeling\".",
            "Adhoc: {n} opgaver venter på fordeling", "{title} (sendt ind af {actor})"),
        [English] = new("{actor} gave you a task", "The task was sent again", "{actor} completed {title}",
            "A colleague",
            "{actor} submitted a task", "{actor} commented on {title}",
            "The task is waiting in Adhoc under \"To distribute\".",
            "Adhoc: {n} tasks waiting to be distributed", "{title} (submitted by {actor})"),
        ["de-DE"] = new("{actor} hat Ihnen eine Aufgabe zugewiesen", "Die Aufgabe wurde erneut gesendet",
            "{actor} hat {title} erledigt", "Ein Kollege",
            "{actor} hat eine Aufgabe eingereicht", "{actor} hat {title} kommentiert",
            "Die Aufgabe wartet in Adhoc unter \"Zur Verteilung\".",
            "Adhoc: {n} Aufgaben warten auf Verteilung", "{title} (eingereicht von {actor})"),
        ["uk-UA"] = new("{actor} доручив(ла) вам завдання", "Завдання надіслано повторно",
            "{actor} виконав(ла) {title}", "Колега",
            "{actor} надіслав(ла) завдання", "{actor} прокоментував(ла) {title}",
            "Завдання чекає в Adhoc у розділі \"До розподілу\".",
            "Adhoc: завдань, що чекають на розподіл: {n}", "{title} (надіслав(ла) {actor})"),
        ["pl-PL"] = new("{actor} przydzielił(a) ci zadanie", "Zadanie wysłano ponownie",
            "{actor} wykonał(a) {title}", "Współpracownik",
            "{actor} przesłał(a) zadanie", "{actor} skomentował(a) {title}",
            "Zadanie czeka w Adhoc w zakładce \"Do rozdzielenia\".",
            "Adhoc: zadania czekające na rozdzielenie: {n}", "{title} (przesłane przez {actor})"),
        ["no-NO"] = new("{actor} har gitt deg en oppgave", "Oppgaven er sendt igjen", "{actor} har utført {title}",
            "En kollega",
            "{actor} har sendt inn en oppgave", "{actor} kommenterte {title}",
            "Oppgaven venter i Adhoc under \"Til fordeling\".",
            "Adhoc: {n} oppgaver venter på fordeling", "{title} (sendt inn av {actor})"),
        ["sv-SE"] = new("{actor} har gett dig en uppgift", "Uppgiften har skickats igen", "{actor} har utfört {title}",
            "En kollega",
            "{actor} har skickat in en uppgift", "{actor} kommenterade {title}",
            "Uppgiften väntar i Adhoc under \"Att fördela\".",
            "Adhoc: {n} uppgifter väntar på att fördelas", "{title} (inskickad av {actor})"),
        ["es-ES"] = new("{actor} te ha asignado una tarea", "La tarea se ha enviado de nuevo",
            "{actor} ha realizado {title}", "Un compañero",
            "{actor} ha enviado una tarea", "{actor} ha comentado {title}",
            "La tarea está esperando en Adhoc en \"Por distribuir\".",
            "Adhoc: {n} tareas pendientes de distribuir", "{title} (enviada por {actor})"),
        ["fr-FR"] = new("{actor} vous a confié une tâche", "La tâche a été renvoyée", "{actor} a terminé {title}",
            "Un collègue",
            "{actor} a soumis une tâche", "{actor} a commenté {title}",
            "La tâche attend dans Adhoc sous \"À répartir\".",
            "Adhoc : {n} tâches à répartir", "{title} (soumise par {actor})"),
        ["it-IT"] = new("{actor} ti ha assegnato un compito", "Il compito è stato inviato di nuovo",
            "{actor} ha completato {title}", "Un collega",
            "{actor} ha inviato un compito", "{actor} ha commentato {title}",
            "Il compito è in attesa in Adhoc sotto \"Da distribuire\".",
            "Adhoc: {n} compiti da distribuire", "{title} (inviato da {actor})"),
        ["nl-NL"] = new("{actor} heeft je een taak gegeven", "De taak is opnieuw verzonden",
            "{actor} heeft {title} uitgevoerd", "Een collega",
            "{actor} heeft een taak ingediend", "{actor} heeft gereageerd op {title}",
            "De taak wacht in Adhoc onder \"Te verdelen\".",
            "Adhoc: {n} taken wachten op verdeling", "{title} (ingediend door {actor})"),
        ["pt-BR"] = new("{actor} atribuiu uma tarefa a você", "A tarefa foi reenviada", "{actor} concluiu {title}",
            "Um colega",
            "{actor} enviou uma tarefa", "{actor} comentou em {title}",
            "A tarefa está aguardando no Adhoc em \"A distribuir\".",
            "Adhoc: {n} tarefas aguardando distribuição", "{title} (enviada por {actor})"),
        ["pt-PT"] = new("{actor} atribuiu-lhe uma tarefa", "A tarefa foi reenviada", "{actor} concluiu {title}",
            "Um colega",
            "{actor} submeteu uma tarefa", "{actor} comentou {title}",
            "A tarefa aguarda no Adhoc em \"Por distribuir\".",
            "Adhoc: {n} tarefas a aguardar distribuição", "{title} (submetida por {actor})"),
        ["fi-FI"] = new("{actor} antoi sinulle tehtävän", "Tehtävä lähetettiin uudelleen",
            "{actor} suoritti tehtävän {title}", "Työkaveri",
            "{actor} lähetti tehtävän", "{actor} kommentoi tehtävää {title}",
            "Tehtävä odottaa Adhocissa kohdassa \"Jaettavana\".",
            "Adhoc: {n} tehtävää odottaa jakamista", "{title} (lähettäjä {actor})"),
        ["et-ET"] = new("{actor} andis sulle ülesande", "Ülesanne saadeti uuesti", "{actor} tegi ülesande {title} ära",
            "Kolleeg",
            "{actor} saatis ülesande", "{actor} kommenteeris ülesannet {title}",
            "Ülesanne ootab Adhocis jaotises \"Jaotamiseks\".",
            "Adhoc: {n} ülesannet ootab jaotamist", "{title} (saatis {actor})"),
        ["lv-LV"] = new("{actor} jums piešķīra uzdevumu", "Uzdevums nosūtīts vēlreiz", "{actor} izpildīja {title}",
            "Kolēģis",
            "{actor} iesniedza uzdevumu", "{actor} komentēja {title}",
            "Uzdevums gaida Adhoc sadaļā \"Sadalei\".",
            "Adhoc: uzdevumi, kas gaida sadali: {n}", "{title} (iesniedza {actor})"),
        ["lt-LT"] = new("{actor} jums skyrė užduotį", "Užduotis išsiųsta pakartotinai", "{actor} atliko {title}",
            "Kolega",
            "{actor} pateikė užduotį", "{actor} pakomentavo {title}",
            "Užduotis laukia Adhoc skiltyje \"Paskirstyti\".",
            "Adhoc: paskirstymo laukiančios užduotys: {n}", "{title} (pateikė {actor})"),
        ["ro-RO"] = new("{actor} ți-a atribuit o sarcină", "Sarcina a fost retrimisă", "{actor} a finalizat {title}",
            "Un coleg",
            "{actor} a trimis o sarcină", "{actor} a comentat {title}",
            "Sarcina așteaptă în Adhoc la \"De repartizat\".",
            "Adhoc: {n} sarcini așteaptă repartizarea", "{title} (trimisă de {actor})"),
        ["bg-BG"] = new("{actor} ви възложи задача", "Задачата е изпратена отново", "{actor} изпълни {title}",
            "Колега",
            "{actor} изпрати задача", "{actor} коментира {title}",
            "Задачата чака в Adhoc в \"За разпределяне\".",
            "Adhoc: задачи, чакащи разпределяне: {n}", "{title} (изпратена от {actor})"),
        ["sk-SK"] = new("{actor} vám pridelil(a) úlohu", "Úloha bola znova odoslaná", "{actor} dokončil(a) {title}",
            "Kolega",
            "{actor} odoslal(a) úlohu", "{actor} okomentoval(a) {title}",
            "Úloha čaká v Adhoc v časti \"Na rozdelenie\".",
            "Adhoc: úlohy čakajúce na rozdelenie: {n}", "{title} (odoslal(a) {actor})"),
        ["sl-SL"] = new("{actor} vam je dodelil/a nalogo", "Naloga je bila ponovno poslana",
            "{actor} je opravil/a {title}", "Sodelavec",
            "{actor} je oddal/a nalogo", "{actor} je komentiral/a {title}",
            "Naloga čaka v Adhoc pod \"Za razdelitev\".",
            "Adhoc: naloge, ki čakajo na razdelitev: {n}", "{title} (oddal/a {actor})"),
        ["is-IS"] = new("{actor} úthlutaði þér verkefni", "Verkefnið var sent aftur", "{actor} lauk {title}",
            "Samstarfsmaður",
            "{actor} sendi inn verkefni", "{actor} skrifaði athugasemd við {title}",
            "Verkefnið bíður í Adhoc undir \"Til úthlutunar\".",
            "Adhoc: {n} verkefni bíða úthlutunar", "{title} (sent inn af {actor})"),
        ["cs-CZ"] = new("{actor} vám přidělil(a) úkol", "Úkol byl znovu odeslán", "{actor} dokončil(a) {title}",
            "Kolega",
            "{actor} odeslal(a) úkol", "{actor} okomentoval(a) {title}",
            "Úkol čeká v Adhoc v části \"K rozdělení\".",
            "Adhoc: úkoly čekající na rozdělení: {n}", "{title} (odeslal(a) {actor})"),
        ["hr-HR"] = new("{actor} vam je dodijelio/la zadatak", "Zadatak je ponovno poslan",
            "{actor} je izvršio/la {title}", "Kolega",
            "{actor} je poslao/la zadatak", "{actor} je komentirao/la {title}",
            "Zadatak čeka u Adhocu pod \"Za raspodjelu\".",
            "Adhoc: zadaci koji čekaju raspodjelu: {n}", "{title} (poslao/la {actor})"),
        ["el-GR"] = new("{actor} σας ανέθεσε μια εργασία", "Η εργασία στάλθηκε ξανά", "{actor} ολοκλήρωσε {title}",
            "Ένας συνάδελφος",
            "{actor} υπέβαλε μια εργασία", "{actor} σχολίασε {title}",
            "Η εργασία περιμένει στο Adhoc στην ενότητα \"Προς διανομή\".",
            "Adhoc: {n} εργασίες περιμένουν διανομή", "{title} (υποβλήθηκε από {actor})"),
        ["hu-HU"] = new("{actor} feladatot adott Önnek", "A feladat újra ki lett küldve", "{actor} elvégezte: {title}",
            "Egy kolléga",
            "{actor} beküldött egy feladatot", "{actor} hozzászólt: {title}",
            "A feladat az Adhocban, az \"Elosztásra vár\" alatt várakozik.",
            "Adhoc: {n} feladat vár elosztásra", "{title} (beküldte: {actor})"),
    };

    /// <summary>The languages that have push texts: "da", "en" and 24 SDK codes such as "de-DE".</summary>
    public static IReadOnlyList<string> SupportedLanguages { get; } = TextsByLanguage.Keys.ToList();

    /// <summary>
    /// Queues one Pending push per site in <paramref name="recipientSiteIds"/>, keyed on <paramref name="eventId"/>;
    /// see the <see cref="AdhocRecipient"/> overload.
    /// </summary>
    public static Task EnqueueAsync(BackendConfigurationPnDbContext db, AdhocAccess access,
        AdhocNotificationType type, AdhocTaskEntity task, int eventId, IEnumerable<int> recipientSiteIds,
        DateTime nowUtc, Func<IReadOnlyCollection<int>, Task<Dictionary<int, string>>>? languages = null) =>
        EnqueueAsync(db, access, type, task, eventId.ToString(),
            recipientSiteIds.Select(site => new AdhocRecipient(site, AdhocNotificationChannel.Push)), nowUtc,
            languages);

    /// <summary>
    /// Queues one Pending row per recipient site, skipping the actor's own sites and keys that already exist (removed
    /// rows included: the unique index covers them). A site listed twice keeps its first entry, so one recipient gets
    /// either a push or an e-mail for a trigger, never both (both channels share the key). A no-op while
    /// <see cref="AdhocSettings.IsDispatchPushEnabledAsync"/> is false, so no backlog builds up while push is off.
    /// Push and per-event e-mail rows are due at <paramref name="nowUtc"/>, summary e-mail rows at
    /// <paramref name="summaryAtUtc"/>.
    /// </summary>
    /// <param name="discriminator">The last part of the dedupe key (§15): an event id, a comment id, ….</param>
    /// <param name="languages">
    /// Looks up the SDK language codes of the recipient sites (a missing site is Danish); only called when there is
    /// something to queue, so a tenant with push off never asks the SDK.
    /// </param>
    public static async Task EnqueueAsync(BackendConfigurationPnDbContext db, AdhocAccess access,
        AdhocNotificationType type, AdhocTaskEntity task, string discriminator, IEnumerable<AdhocRecipient> recipients,
        DateTime nowUtc, Func<IReadOnlyCollection<int>, Task<Dictionary<int, string>>>? languages = null,
        DateTime? summaryAtUtc = null)
    {
        var bySite = Recipients(access, recipients);
        if (bySite.Count == 0 || !await AdhocSettings.IsDispatchPushEnabledAsync(db))
        {
            return;
        }

        var languageBySite = languages == null ? null : await languages(bySite.Keys.ToList());
        var keys = bySite.Values.ToDictionary(r => DedupeKey(type, task.Id, r.SiteId, discriminator));
        var keyList = keys.Keys.ToList();
        var existing = (await db.AdhocNotifications.AsNoTracking()
                .Where(n => keyList.Contains(n.DedupeKey))
                .Select(n => n.DedupeKey)
                .ToListAsync())
            .ToHashSet();

        foreach (var (key, recipient) in keys.Where(k => !existing.Contains(k.Key)))
        {
            var language = languageBySite?.GetValueOrDefault(recipient.SiteId);
            var summary = recipient.Channel == AdhocNotificationChannel.Email && recipient.Summary;
            await new AdhocNotification
            {
                Type = type,
                AdhocTaskId = task.Id,
                RecipientSiteId = recipient.SiteId,
                RecipientUserId = recipient.UserId,
                Channel = recipient.Channel,
                PayloadJson = Payload(type, recipient, access.Actor.Name, task.Title, language),
                Status = AdhocNotificationStatus.Pending,
                Attempts = 0,
                NextAttemptAt = summary ? summaryAtUtc ?? nowUtc : nowUtc,
                DedupeKey = key,
            }.Create(db);
        }
    }

    /// <summary>
    /// The row payload: push <c>{title, body}</c>; per-event e-mail <c>{mode:"event", to, title, body}</c> (title =
    /// subject); summary e-mail <c>{mode:"summary", to, subject, line}</c>, the subject keeping {n} for the service.
    /// </summary>
    private static string Payload(AdhocNotificationType type, AdhocRecipient recipient, string actorName,
        string taskTitle, string? language)
    {
        if (recipient.Channel == AdhocNotificationChannel.Push)
        {
            var (title, body) = Render(type, actorName, taskTitle, language);
            return JsonSerializer.Serialize(new { title, body }, PayloadJson);
        }

        if (recipient.Summary)
        {
            var (subject, line) = RenderSummaryParts(actorName, taskTitle, language);
            return JsonSerializer.Serialize(new { mode = "summary", to = recipient.Email, subject, line }, PayloadJson);
        }

        var (mailSubject, text) = RenderSubmittedEmail(actorName, taskTitle, language);
        return JsonSerializer.Serialize(new { mode = "event", to = recipient.Email, title = mailSubject, body = text },
            PayloadJson);
    }

    /// <summary>The next local <see cref="UserNotificationPreferenceDefaults.DailySummaryMinutes"/> strictly after now, in UTC.</summary>
    public static DateTime NextSummaryUtc(DateTime nowUtc, TimeZoneInfo zone)
    {
        var today = AdhocDeadline.Today(nowUtc, zone);
        var at = AdhocDeadline.EffectiveUtc(today, UserNotificationPreferenceDefaults.DailySummaryMinutes, zone);
        return at > nowUtc
            ? at
            : AdhocDeadline.EffectiveUtc(today.AddDays(1), UserNotificationPreferenceDefaults.DailySummaryMinutes, zone);
    }

    /// <summary>
    /// The live recipients by site, the first entry per site, minus the actor's own sites (J10: nobody is notified of
    /// their own action).
    /// </summary>
    private static Dictionary<int, AdhocRecipient> Recipients(AdhocAccess access, IEnumerable<AdhocRecipient> recipients)
    {
        var bySite = new Dictionary<int, AdhocRecipient>();
        foreach (var recipient in recipients.Where(r => r.SiteId > 0 && !access.IsOwnSite(r.SiteId)).OrderBy(r => r.SiteId))
        {
            bySite.TryAdd(recipient.SiteId, recipient);
        }

        return bySite;
    }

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

    /// <summary>The push texts in the language <see cref="ResolveLanguage"/> picks for <paramref name="languageCode"/>.</summary>
    public static (string Title, string Body) Render(AdhocNotificationType type, string actorName, string taskTitle,
        string? languageCode = null)
    {
        var texts = TextsFor(languageCode);
        var (title, body) = type switch
        {
            AdhocNotificationType.Assigned => (texts.Assigned, TaskBody),
            AdhocNotificationType.Resent => (texts.Resent, TaskBody),
            AdhocNotificationType.CompletedToCreator => (texts.CompletedToCreator, AdhocBody),
            AdhocNotificationType.SubmittedToLeaders => (texts.SubmittedToLeaders, TaskBody),
            // No comment text on the lock screen.
            AdhocNotificationType.Comment => (texts.Comment, AdhocBody),
            AdhocNotificationType.Overdue => throw new ArgumentOutOfRangeException(nameof(type), type,
                "Overdue is rendered by the service plugin (AdhocOverdueTexts)."),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No push text for this notification type."),
        };

        return (Fill(texts, title, actorName, taskTitle), Fill(texts, body, actorName, taskTitle));
    }

    /// <summary>
    /// The per-event e-mail to a leader without the app: subject = the submitted push title, text = the task title, a
    /// blank line and <see cref="PushTexts.SubmittedEmailLine"/>.
    /// </summary>
    public static (string Subject, string Text) RenderSubmittedEmail(string actorName, string taskTitle,
        string? languageCode)
    {
        var texts = TextsFor(languageCode);
        return (Fill(texts, texts.SubmittedToLeaders, actorName, taskTitle),
            $"{taskTitle}\n\n{texts.SubmittedEmailLine}");
    }

    /// <summary>
    /// One task's part of the daily summary e-mail: the subject template (with {n} left for the service to fill with
    /// the line count) and the task's line.
    /// </summary>
    public static (string SubjectTemplate, string Line) RenderSummaryParts(string actorName, string taskTitle,
        string? languageCode)
    {
        var texts = TextsFor(languageCode);
        return (texts.SummarySubject, Fill(texts, texts.SummaryLine, actorName, taskTitle));
    }

    private static PushTexts TextsFor(string? languageCode) => TextsByLanguage[ResolveLanguage(languageCode)];

    private static string Fill(PushTexts texts, string template, string actorName, string taskTitle)
    {
        var actor = string.IsNullOrWhiteSpace(actorName) ? texts.NoName : actorName.Trim();
        return template.Replace("{actor}", actor).Replace("{title}", taskTitle);
    }

    /// <summary>§15: {type}:{taskId}:{recipient}:{eventId}, the recipient as "s{siteId}".</summary>
    public static string DedupeKey(AdhocNotificationType type, int taskId, int siteId, int eventId) =>
        DedupeKey(type, taskId, siteId, eventId.ToString());

    /// <summary>§15: {type}:{taskId}:s{siteId}:{discriminator}.</summary>
    public static string DedupeKey(AdhocNotificationType type, int taskId, int siteId, string discriminator) =>
        $"{(int)type}:{taskId}:s{siteId}:{discriminator}";
}
