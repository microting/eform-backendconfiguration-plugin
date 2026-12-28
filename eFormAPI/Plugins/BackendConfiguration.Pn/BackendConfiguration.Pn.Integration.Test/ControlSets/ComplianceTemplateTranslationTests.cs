#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions.Translation;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NSubstitute;

/// <summary>
/// "Oversæt N skabeloner" (P4): the count of templates that miss a translation in an active language, and the run
/// that fills them through the plugin's TemplateTranslationFiller with the host translator (a substitute answering
/// "[target] source", like the CI translator). Only missing rows are written: existing translations, Danish copies
/// and texts kept by a ControlTranslationEdit marker (Niels's English word list, hand edits) stay as they are.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceTemplateTranslationTests : ControlSetsServiceTestBase
{
    private ITranslationService _translator = null!;
    private int _englishId;
    private int _ukrainianId;
    private List<int> _targets = [];

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        _translator = Substitute.For<ITranslationService>();
        _translator.IsConfigured.Returns(true);
        _translator.TranslateText(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(ci => Task.FromResult(
                new OperationDataResult<string>(true, "", $"[{ci.ArgAt<string>(2)}] {ci.ArgAt<string>(0)}")));
        services.AddSingleton(_translator);
        // The plugin's own registration: the filler resolves the host translator above.
        services.AddTransient<ITemplateTranslationFiller, TemplateTranslationFiller>();
        services.AddTransient<IComplianceTemplateTranslationService, ComplianceTemplateTranslationService>();
    }

    [SetUp]
    public async Task ActiveLanguagesAndNoTemplates()
    {
        _translator.IsConfigured.Returns(true);
        _englishId = await EnsureActiveLanguageAsync("English", "en-US");
        _ukrainianId = await EnsureActiveLanguageAsync("Українська", "uk-UA");
        _targets = await MicrotingDbContext!.Languages.AsNoTracking()
            .Where(x => x.IsActive && x.LanguageCode != "da").Select(x => x.Id).ToListAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTranslationEdits.ExecuteDeleteAsync();
        await db.ControlTemplates.ExecuteUpdateAsync(s =>
            s.SetProperty(x => x.WorkflowState, Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed));
    }

    private async Task<int> EnsureActiveLanguageAsync(string name, string code)
    {
        var language = await MicrotingDbContext!.Languages.FirstOrDefaultAsync(x => x.LanguageCode == code);
        if (language == null)
        {
            language = new Language { Name = name, LanguageCode = code, IsActive = true };
            await MicrotingDbContext.Languages.AddAsync(language);
        }
        else
        {
            language.IsActive = true;
        }

        await MicrotingDbContext.SaveChangesAsync();
        return language.Id;
    }

    private Task<T> TranslationAsync<T>(Func<IComplianceTemplateTranslationService, Task<T>> call) =>
        RequestAsync(call);

    private async Task<ComplianceTemplateTranslationStatusModel> StatusAsync()
    {
        var status = await TranslationAsync(x => x.GetStatusAsync());
        Assert.That(status.Success, Is.True, status.Message);
        return status.Model;
    }

    /// <summary>A translated template ("Planlagt kontrol") with one number field; returns its id and field id.</summary>
    private async Task<(int TemplateId, int FormId, int FieldId)> TranslatedTemplateAsync(string name, string label)
    {
        var templateId = await TemplateAsync(name, new SeedField(label));
        await using var db = CreateFreshBackendConfigurationDbContext();
        var formId = await db.ControlTemplates.Where(x => x.Id == templateId).Select(x => x.CheckListId).SingleAsync();
        var fieldId = await db.ControlTemplateFields.Where(x => x.ControlTemplateId == templateId)
            .Select(x => x.FieldId).SingleAsync();
        return (templateId, formId, fieldId);
    }

    private async Task<string?> FieldTextAsync(int fieldId, int languageId)
    {
        MicrotingDbContext!.ChangeTracker.Clear();
        return await MicrotingDbContext.FieldTranslations.AsNoTracking()
            .Where(x => x.FieldId == fieldId && x.LanguageId == languageId && x.WorkflowState != "removed")
            .OrderBy(x => x.Id).Select(x => x.Text).FirstAsync();
    }

    private async Task<string?> NameAsync(int formId, int languageId)
    {
        MicrotingDbContext!.ChangeTracker.Clear();
        return await MicrotingDbContext.CheckListTranslations.AsNoTracking()
            .Where(x => x.CheckListId == formId && x.LanguageId == languageId && x.WorkflowState != "removed")
            .OrderBy(x => x.Id).Select(x => x.Text).FirstAsync();
    }

    private async Task SetFieldTextAsync(int fieldId, int languageId, string text)
    {
        await MicrotingDbContext!.FieldTranslations.Where(x => x.FieldId == fieldId && x.LanguageId == languageId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Text, text));
    }

    private async Task MarkAsync(int templateId, ControlTextKind kind, int subjectId, int languageId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await ComplianceTemplateService.MarkEditedAsync(db, templateId, kind, subjectId, languageId, CancellationToken.None);
    }

    private async Task DeleteFieldRowsAsync(int fieldId, params int[] languageIds)
    {
        await MicrotingDbContext!.FieldTranslations
            .Where(x => x.FieldId == fieldId && languageIds.Contains(x.LanguageId)).ExecuteDeleteAsync();
    }

    [Test]
    public async Task Status_CountsTemplatesWithAMissingRow_NotADanishCopy()
    {
        await TranslatedTemplateAsync("Vandsystem", "Drikkenipler virker");
        var missing = await TranslatedTemplateAsync("Fodersystem", "Doseringer kontrolleret");
        var missingName = await TranslatedTemplateAsync("Siloer", "Ingen revner");
        var copied = await TranslatedTemplateAsync("Gyllebeholder", "pH");
        Assert.That((await StatusAsync()).TemplateCount, Is.EqualTo(0), "arrange: every template is translated");

        // A field label and a template name without a row in one active language; a label that equals the Danish
        // ("pH" is "pH" in English) is a translation like any other.
        await DeleteFieldRowsAsync(missing.FieldId, _ukrainianId);
        await MicrotingDbContext!.CheckListTranslations
            .Where(x => x.CheckListId == missingName.FormId && x.LanguageId == _englishId).ExecuteDeleteAsync();
        await SetFieldTextAsync(copied.FieldId, _englishId, "pH");

        var status = await StatusAsync();
        Assert.Multiple(() =>
        {
            Assert.That(status.TemplateCount, Is.EqualTo(2));
            Assert.That(status.Available, Is.True);
        });
    }

    [Test]
    public async Task TranslateAll_FillsEveryActiveLanguage_AndKeepsEveryExistingText()
    {
        var missing = await TranslatedTemplateAsync("Fodersystem", "Doseringer kontrolleret");
        var worded = await TranslatedTemplateAsync("Vandsystem", "Drikkenipler virker");

        // Every non-Danish row of one field is gone. Niels's English word is kept by its marker; the Ukrainian row
        // of that field is gone.
        await DeleteFieldRowsAsync(missing.FieldId, _targets.ToArray());
        await SetFieldTextAsync(worded.FieldId, _englishId, "Drinking nipples work");
        await MarkAsync(worded.TemplateId, ControlTextKind.FieldLabel, worded.FieldId, _englishId);
        await DeleteFieldRowsAsync(worded.FieldId, _ukrainianId);
        var englishName = await NameAsync(missing.FormId, _englishId);
        Assert.That((await StatusAsync()).TemplateCount, Is.EqualTo(2), "arrange");

        var result = await TranslationAsync(x => x.TranslateAllAsync());

        Assert.That(result.Success, Is.True, result.Message);
        foreach (var target in _targets)
        {
            var code = await MicrotingDbContext!.Languages.Where(x => x.Id == target).Select(x => x.LanguageCode)
                .SingleAsync();
            Assert.That(await FieldTextAsync(missing.FieldId, target), Is.EqualTo($"[{code}] Doseringer kontrolleret"),
                $"the missing field label in {code}");
        }

        Assert.Multiple(async () =>
        {
            Assert.That(result.Model.Templates, Is.EqualTo(2));
            Assert.That(result.Model.Untranslated, Is.EqualTo(0));
            Assert.That(result.Model.Stopped, Is.False);
            Assert.That(result.Model.Remaining, Is.EqualTo(0));
            Assert.That(await NameAsync(missing.FormId, _englishId), Is.EqualTo(englishName),
                "an existing translation is not rewritten");
            Assert.That(await FieldTextAsync(worded.FieldId, _englishId), Is.EqualTo("Drinking nipples work"),
                "the marked English word is never written");
            Assert.That(await FieldTextAsync(worded.FieldId, _ukrainianId), Is.EqualTo("[uk-UA] Drikkenipler virker"));
            Assert.That((await StatusAsync()).TemplateCount, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task TranslateAll_FillsOneBatchPerCall()
    {
        var made = new List<int>();
        for (var i = 0; i <= ComplianceTemplateTranslationService.BatchSize; i++)
        {
            var template = await TranslatedTemplateAsync($"Skabelon {i}", $"Punkt {i}");
            made.Add(template.FieldId);
        }

        foreach (var fieldId in made)
        {
            await DeleteFieldRowsAsync(fieldId, _ukrainianId);
        }

        var first = await TranslationAsync(x => x.TranslateAllAsync());
        var second = await TranslationAsync(x => x.TranslateAllAsync());

        Assert.Multiple(() =>
        {
            Assert.That((first.Model.Templates, first.Model.Remaining),
                Is.EqualTo((ComplianceTemplateTranslationService.BatchSize, 1)));
            Assert.That((second.Model.Templates, second.Model.Remaining), Is.EqualTo((1, 0)));
        });
    }

    [Test]
    public async Task WithoutATranslator_TheButtonIsNotOffered_AndTheRunIsRefused()
    {
        var missing = await TranslatedTemplateAsync("Fodersystem", "Doseringer kontrolleret");
        await DeleteFieldRowsAsync(missing.FieldId, _ukrainianId);
        _translator.IsConfigured.Returns(false);

        var status = await StatusAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(status.TemplateCount, Is.EqualTo(1));
            Assert.That(status.Available, Is.False);
            Assert.That(await StatusOfAsync(() => TranslationAsync(x => x.TranslateAllAsync())), Is.EqualTo(409));
            Assert.That(await MicrotingDbContext!.FieldTranslations.AnyAsync(x =>
                x.FieldId == missing.FieldId && x.LanguageId == _ukrainianId), Is.False, "nothing is written");
        });
    }
}
