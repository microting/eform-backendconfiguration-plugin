#nullable enable
using System.Linq;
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

    /// <summary>The types the outbox sends today; SubmittedToLeaders, Comment and Overdue have no push yet.</summary>
    private static readonly AdhocNotificationType[] PushedTypes =
    [
        AdhocNotificationType.Assigned, AdhocNotificationType.Resent, AdhocNotificationType.CompletedToCreator,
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
}
