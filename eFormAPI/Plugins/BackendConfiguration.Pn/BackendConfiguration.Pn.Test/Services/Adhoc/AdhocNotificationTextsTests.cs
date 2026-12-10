#nullable enable
using System;
using System.Linq;
using System.Text.RegularExpressions;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.Adhoc;

/// <summary>The push texts in every app language and the language fallback (WS-Q, #1598).</summary>
[TestFixture]
public class AdhocNotificationTextsTests
{
    private const string Actor = "Jane Doe";
    private const string Title = "Skift filter";

    /// <summary>The types the plugin renders; Overdue is rendered by the service plugin.</summary>
    private static readonly AdhocNotificationType[] PushedTypes =
    [
        AdhocNotificationType.Assigned, AdhocNotificationType.Resent, AdhocNotificationType.CompletedToCreator,
        AdhocNotificationType.SubmittedToLeaders, AdhocNotificationType.Comment,
    ];

    [TestCase(null, "da")]
    [TestCase("", "da")]
    [TestCase("da", "da")]
    [TestCase("da-DK", "da")]
    [TestCase("en-US", "en")]
    [TestCase("de-DE", "de-DE")]
    [TestCase("DE-de", "de-DE")]
    [TestCase("pt-BR", "pt-BR")]
    [TestCase("pt-PT", "pt-PT")]
    [TestCase("tr-TR", "en")]
    [TestCase("xx", "en")]
    public void ResolveLanguage_PicksTheSupportedLanguage(string? code, string expected)
    {
        Assert.That(AdhocNotificationOutbox.ResolveLanguage(code), Is.EqualTo(expected));
    }

    [Test]
    public void SupportedLanguages_AreDanishEnglishAndTheSdkCodesWithAPluginLocale()
    {
        Assert.That(AdhocNotificationOutbox.SupportedLanguages, Is.EquivalentTo(new[]
        {
            "da", "en", "de-DE", "uk-UA", "pl-PL", "no-NO", "sv-SE", "es-ES", "fr-FR", "it-IT", "nl-NL", "pt-BR",
            "pt-PT", "fi-FI", "et-ET", "lv-LV", "lt-LT", "ro-RO", "bg-BG", "sk-SK", "sl-SL", "is-IS", "cs-CZ",
            "hr-HR", "el-GR", "hu-HU",
        }));
    }

    [Test]
    public void EveryLanguageHasEveryType()
    {
        foreach (var type in PushedTypes)
        {
            var danish = AdhocNotificationOutbox.Render(type, Actor, Title, "da");
            var danishNamesActor = (danish.Title + danish.Body).Contains(Actor);
            var danishNamesTitle = (danish.Title + danish.Body).Contains(Title);
            foreach (var language in AdhocNotificationOutbox.SupportedLanguages)
            {
                var (title, body) = AdhocNotificationOutbox.Render(type, Actor, Title, language);
                var text = title + body;
                Assert.Multiple(() =>
                {
                    Assert.That(title, Is.Not.Empty, $"{language} {type}");
                    Assert.That(text, Does.Not.Contain("{"), $"{language} {type}: unfilled placeholder");
                    Assert.That(text.Contains(Actor), Is.EqualTo(danishNamesActor), $"{language} {type}: actor");
                    Assert.That(text.Contains(Title), Is.EqualTo(danishNamesTitle), $"{language} {type}: title");
                });
            }
        }
    }

    [Test]
    public void EveryLanguageButEnglishIsTranslated()
    {
        var english = AdhocNotificationOutbox.Render(AdhocNotificationType.Resent, Actor, Title, "en");
        foreach (var language in AdhocNotificationOutbox.SupportedLanguages.Where(l => l != "en"))
        {
            Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.Resent, Actor, Title, language).Title,
                Is.Not.EqualTo(english.Title), language);
        }
    }

    [Test]
    public void NoName_IsTranslated()
    {
        var title = AdhocNotificationOutbox.Render(AdhocNotificationType.Assigned, "", "T", "de-DE").Title;

        Assert.That(title, Does.Not.Contain("En kollega").And.Not.Contain("A colleague"));
        // German speaks "Sie", like the web texts.
        Assert.That(title, Is.EqualTo("Ein Kollege hat Ihnen eine Aufgabe zugewiesen"));
    }

    [Test]
    public void German_IsNotEnglish()
    {
        Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.Assigned, Actor, "T", "de-DE").Title,
            Is.Not.EqualTo(AdhocNotificationOutbox.Render(AdhocNotificationType.Assigned, Actor, "T", "en-US").Title));
    }

    [Test]
    public void BrazilianPortuguese_IsNotEuropeanPortuguese()
    {
        Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.Assigned, Actor, "T", "pt-BR").Title,
            Is.Not.EqualTo(AdhocNotificationOutbox.Render(AdhocNotificationType.Assigned, Actor, "T", "pt-PT").Title));
    }

    [Test]
    public void EveryLanguageHasTheEmailTexts()
    {
        var danishSummary = AdhocNotificationOutbox.RenderSummaryParts(Actor, Title, "da");
        foreach (var language in AdhocNotificationOutbox.SupportedLanguages)
        {
            var (subject, text) = AdhocNotificationOutbox.RenderSubmittedEmail(Actor, Title, language);
            var (template, one, line) = AdhocNotificationOutbox.RenderSummaryParts(Actor, Title, language);
            Assert.Multiple(() =>
            {
                Assert.That(subject, Does.Contain(Actor).And.Not.Contain("{"), language);
                Assert.That(text, Does.StartWith(Title + "\n\n").And.Not.Contain("{"), language);
                Assert.That(text.Length, Is.GreaterThan(Title.Length + 10), language);
                Assert.That(template, Does.Contain("{n}").And.Contain("Adhoc"), language);
                Assert.That(template.Replace("{n}", ""), Does.Not.Contain("{"), language);
                Assert.That(one, Does.Contain("1").And.Contain("Adhoc").And.Not.Contain("{"), language);
                Assert.That(line, Does.Contain(Actor).And.Contain(Title).And.Not.Contain("{"), language);
                if (language != "da")
                {
                    Assert.That(template, Is.Not.EqualTo(danishSummary.SubjectTemplate), language);
                }
            });
        }
    }

    [Test]
    public void Danish_SubmittedAndComment()
    {
        Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.SubmittedToLeaders, Actor, "Lækage i stald 3", "da"),
            Is.EqualTo(("Jane Doe har sendt en opgave ind", "Lækage i stald 3 · Adhoc")));
        Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.Comment, Actor, "Lækage i stald 3", "da"),
            Is.EqualTo(("Jane Doe kommenterede Lækage i stald 3", "Adhoc")));
    }

    [Test]
    public void SubmittedEmail_Danish()
    {
        Assert.That(AdhocNotificationOutbox.RenderSubmittedEmail(Actor, "Lækage", "da"),
            Is.EqualTo(("Jane Doe har sendt en opgave ind", "Lækage\n\nOpgaven venter i Adhoc under \"Til fordeling\".")));
    }

    [Test]
    public void SummaryParts_KeepTheCountPlaceholder()
    {
        Assert.That(AdhocNotificationOutbox.RenderSummaryParts(Actor, "Lækage", "da"),
            Is.EqualTo(("Adhoc: {n} opgaver venter på fordeling", "Adhoc: 1 opgave venter på fordeling",
                "Lækage (sendt ind af Jane Doe)")));
        Assert.That(AdhocNotificationOutbox.RenderSummaryParts(Actor, "Leak", "en-US"),
            Is.EqualTo(("Adhoc: {n} tasks waiting to be distributed", "Adhoc: 1 task waiting to be distributed",
                "Leak (submitted by Jane Doe)")));
    }

    [Test]
    public void German_UsesSie()
    {
        var du = new Regex(@"\b(du|dich|dir|dein\w*)\b", RegexOptions.IgnoreCase);
        var (subject, text) = AdhocNotificationOutbox.RenderSubmittedEmail(Actor, "T", "de-DE");
        var (template, one, line) = AdhocNotificationOutbox.RenderSummaryParts(Actor, "T", "de-DE");
        foreach (var type in PushedTypes)
        {
            var (title, body) = AdhocNotificationOutbox.Render(type, Actor, "T", "de-DE");
            Assert.That(du.IsMatch(title + " " + body), Is.False, type.ToString());
        }

        Assert.That(du.IsMatch(string.Join(" ", subject, text, template, one, line)), Is.False);
    }

    [Test]
    public void Overdue_IsNotRenderedHere()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            AdhocNotificationOutbox.Render(AdhocNotificationType.Overdue, Actor, Title, "da"));
        Assert.That(ex!.Message, Does.Contain("Overdue is rendered by the service plugin (AdhocOverdueTexts)."));
    }

    // The daily summary is due at the next 07:00 in the tenant zone, strictly after now.
    [TestCase("2026-12-10T10:00:00Z", "2026-12-11T06:00:00Z")]
    [TestCase("2026-12-10T05:59:00Z", "2026-12-10T06:00:00Z")]
    [TestCase("2026-12-10T06:00:00Z", "2026-12-11T06:00:00Z")]
    [TestCase("2026-07-01T04:00:00Z", "2026-07-01T05:00:00Z")]
    [TestCase("2026-10-24T20:00:00Z", "2026-10-25T06:00:00Z")]
    public void NextSummaryUtc_IsTheNext0700Local(string now, string expected)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        var parse = (string v) => DateTime.Parse(v, null, System.Globalization.DateTimeStyles.AdjustToUniversal);

        Assert.That(AdhocNotificationOutbox.NextSummaryUtc(parse(now), zone), Is.EqualTo(parse(expected)));
    }
}
