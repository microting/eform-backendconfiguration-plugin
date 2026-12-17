/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
*/


namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Services.ComplianceTemplates;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// The template translation filler against a real SDK form (parent page, one child page, a text field, a
/// single-select with options) and the real plugin tables. The translator is a fake that answers
/// "[target] source", like the CI translator.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class TemplateTranslationFillerTests : TestBaseSetup
{
    private const string FormXml = @"
<?xml version='1.0' encoding='UTF-8'?>
<Main>
    <Id>9101</Id>
    <Repeated>0</Repeated>
    <Label>Egenkontrol</Label>
    <StartDate>2017-07-07</StartDate>
    <EndDate>2027-07-07</EndDate>
    <Language>da</Language>
    <MultiApproval>false</MultiApproval>
    <FastNavigation>false</FastNavigation>
    <Review>false</Review>
    <Summary>false</Summary>
    <DisplayOrder>0</DisplayOrder>
    <ElementList>
        <Element type='DataElement'>
            <Id>9101</Id>
            <Label>Side</Label>
            <Description><![CDATA[Sidebeskrivelse]]></Description>
            <DisplayOrder>0</DisplayOrder>
            <ReviewEnabled>false</ReviewEnabled>
            <ManualSync>false</ManualSync>
            <ExtraFieldsEnabled>false</ExtraFieldsEnabled>
            <DoneButtonDisabled>false</DoneButtonDisabled>
            <ApprovalEnabled>false</ApprovalEnabled>
            <DataItemList>
                <DataItem type='Text'>
                    <Id>91011</Id>
                    <Label>Aflæsning</Label>
                    <Description><![CDATA[Noter måleren]]></Description>
                    <DisplayOrder>1</DisplayOrder>
                    <GeolocationEnabled>false</GeolocationEnabled>
                    <Value />
                    <ReadOnly>false</ReadOnly>
                    <Mandatory>false</Mandatory>
                    <MaxLength>100</MaxLength>
                    <MinValue>0</MinValue>
                    <GeolocationHidden>false</GeolocationHidden>
                    <Multi>1</Multi>
                    <GeolocationForced>false</GeolocationForced>
                    <Split>false</Split>
                    <Color>e8eaf6</Color>
                </DataItem>
                <DataItem type='SingleSelect'>
                    <Id>91012</Id>
                    <Label>Tilstand</Label>
                    <Description><![CDATA[Vælg tilstand]]></Description>
                    <DisplayOrder>2</DisplayOrder>
                    <Mandatory>false</Mandatory>
                    <KeyValuePairList>
                        <KeyValuePair>
                            <Key>1</Key>
                            <Value><![CDATA[God]]></Value>
                            <Selected>false</Selected>
                            <DisplayOrder>1</DisplayOrder>
                        </KeyValuePair>
                        <KeyValuePair>
                            <Key>2</Key>
                            <Value><![CDATA[Dårlig]]></Value>
                            <Selected>false</Selected>
                            <DisplayOrder>2</DisplayOrder>
                        </KeyValuePair>
                    </KeyValuePairList>
                </DataItem>
            </DataItemList>
        </Element>
    </ElementList>
</Main>";

    private sealed class FakeTranslator(bool fails = false)
    {
        public List<(string Text, string Target)> Calls { get; } = [];

        public bool Fails { get; set; } = fails;

        public Task<OperationDataResult<string>> TranslateText(string text, string target)
        {
            Calls.Add((text, target));
            return Task.FromResult(Fails
                ? new OperationDataResult<string>(false, "Translate failed (403)")
                : new OperationDataResult<string>(true, "", $"[{target}] {text}"));
        }
    }

    private Core _core = null!;
    private int _formId;
    private int _pageId;
    private int _textFieldId;
    private int _selectFieldId;
    private List<int> _optionIds = [];
    private int _templateId;
    private int _danishId;
    private List<Language> _targets = [];
    private Language _inactive = null!;

    [SetUp]
    public async Task SetupForm()
    {
        _core = await GetCore();
        _danishId = (await EnsureLanguage("Dansk", "da", true)).Id;
        await EnsureLanguage("English", "en-US", true);
        await EnsureLanguage("Deutsch", "de-DE", true);
        _inactive = await EnsureLanguage("Francais", "fr-FR", false);
        _targets = await MicrotingDbContext!.Languages
            .Where(x => x.IsActive && x.LanguageCode != "da").ToListAsync();

        var main = await _core.TemplateFromXml(FormXml);
        _formId = await _core.TemplateCreate(main);
        _pageId = await MicrotingDbContext.CheckLists.Where(x => x.ParentId == _formId).Select(x => x.Id).SingleAsync();
        var fields = await MicrotingDbContext.Fields.Where(x => x.CheckListId == _pageId).OrderBy(x => x.DisplayIndex)
            .ToListAsync();
        _textFieldId = fields[0].Id;
        _selectFieldId = fields[1].Id;
        _optionIds = await MicrotingDbContext.FieldOptions.Where(x => x.FieldId == _selectFieldId).OrderBy(x => x.Id)
            .Select(x => x.Id).ToListAsync();

        // Only the Danish texts exist; every other language is filled by the filler.
        await MicrotingDbContext.CheckListTranslations.Where(x => x.LanguageId != _danishId).ExecuteDeleteAsync();
        await MicrotingDbContext.FieldTranslations.Where(x => x.LanguageId != _danishId).ExecuteDeleteAsync();
        await MicrotingDbContext.FieldOptionTranslations.Where(x => x.LanguageId != _danishId).ExecuteDeleteAsync();

        var template = new ControlTemplate { CheckListId = _formId, Type = ControlTemplateType.ScheduledControl };
        await template.Create(BackendConfigurationPnDbContext!);
        _templateId = template.Id;
    }

    private async Task<Language> EnsureLanguage(string name, string code, bool active)
    {
        var language = await MicrotingDbContext!.Languages.FirstOrDefaultAsync(x => x.LanguageCode == code);
        if (language == null)
        {
            language = new Language { Name = name, LanguageCode = code, IsActive = active };
            await MicrotingDbContext.Languages.AddAsync(language);
        }
        else
        {
            language.IsActive = active;
        }

        await MicrotingDbContext.SaveChangesAsync();
        return language;
    }

    private TemplateTranslationFiller Filler(FakeTranslator? translator) =>
        new(translator == null ? null : translator.TranslateText, NullLogger<TemplateTranslationFiller>.Instance);

    private Task<TemplateTranslationResult> Fill(FakeTranslator? translator,
        params (ControlTextKind Kind, int SubjectId)[]? changed) =>
        Filler(translator).FillAsync(MicrotingDbContext!, BackendConfigurationPnDbContext!, _templateId,
            changed == null ? null : changed.ToHashSet());

    private Task<TemplateTranslationResult> FillAll(FakeTranslator? translator) =>
        Filler(translator).FillAsync(MicrotingDbContext!, BackendConfigurationPnDbContext!, _templateId, null);

    private async Task<CheckListTranslation> PageRow(int languageId) =>
        await MicrotingDbContext!.CheckListTranslations.AsNoTracking()
            .SingleAsync(x => x.CheckListId == _formId && x.LanguageId == languageId);

    private async Task<FieldTranslation> FieldRow(int fieldId, int languageId) =>
        await MicrotingDbContext!.FieldTranslations.AsNoTracking()
            .SingleAsync(x => x.FieldId == fieldId && x.LanguageId == languageId);

    private async Task MarkEdited(ControlTextKind kind, int subjectId, int languageId)
    {
        await new ControlTranslationEdit
        {
            ControlTemplateId = _templateId, LanguageId = languageId, TextKind = kind, SubjectId = subjectId
        }.Create(BackendConfigurationPnDbContext!);
    }

    private async Task ChangeDanishName(string text)
    {
        var row = await MicrotingDbContext!.CheckListTranslations.SingleAsync(x =>
            x.CheckListId == _formId && x.LanguageId == _danishId);
        row.Text = text;
        await row.Update(MicrotingDbContext);
    }

    private static string Code(Language language) => language.LanguageCode!;

    [Test]
    public async Task Fill_NoTranslator_WritesDanishForEveryLanguage()
    {
        var result = await FillAll(null);

        Assert.That(result.Translated, Is.EqualTo(0));
        Assert.That(result.FellBackToDanish, Is.GreaterThan(0));
        foreach (var target in _targets)
        {
            Assert.That((await PageRow(target.Id)).Text, Is.EqualTo("Egenkontrol"));
            Assert.That((await FieldRow(_textFieldId, target.Id)).Text, Is.EqualTo("Aflæsning"));
        }
    }

    [Test]
    public async Task Fill_MarkedText_IsNeverOverwritten()
    {
        await FillAll(new FakeTranslator());
        var english = _targets.Single(x => x.LanguageCode == "en-US");
        var german = _targets.Single(x => x.LanguageCode == "de-DE");
        var row = await MicrotingDbContext!.CheckListTranslations.SingleAsync(x =>
            x.CheckListId == _formId && x.LanguageId == english.Id);
        row.Text = "Hand-written title";
        await row.Update(MicrotingDbContext);
        await MarkEdited(ControlTextKind.TemplateName, _formId, english.Id);

        await ChangeDanishName("Ny egenkontrol");
        await Fill(new FakeTranslator(), (ControlTextKind.TemplateName, _formId));

        Assert.That((await PageRow(english.Id)).Text, Is.EqualTo("Hand-written title"));
        Assert.That((await PageRow(german.Id)).Text, Is.EqualTo("[de-DE] Ny egenkontrol"));
    }

    [Test]
    public async Task Fill_MarkedText_IsNeverWrittenToANewRowEither()
    {
        var english = _targets.Single(x => x.LanguageCode == "en-US");
        await MarkEdited(ControlTextKind.FieldLabel, _textFieldId, english.Id);

        await FillAll(new FakeTranslator());

        Assert.That((await FieldRow(_textFieldId, english.Id)).Text, Is.Null);
        Assert.That((await FieldRow(_textFieldId, english.Id)).Description, Is.EqualTo("[en-US] Noter måleren"));
    }

    [Test]
    public async Task Fill_RemovedMarker_TextIsTranslatedAgain()
    {
        await FillAll(new FakeTranslator());
        var english = _targets.Single(x => x.LanguageCode == "en-US");
        await MarkEdited(ControlTextKind.TemplateName, _formId, english.Id);
        var marker = await BackendConfigurationPnDbContext!.ControlTranslationEdits.SingleAsync(x => x.ControlTemplateId == _templateId);
        await marker.Delete(BackendConfigurationPnDbContext);

        await ChangeDanishName("Ny egenkontrol");
        await Fill(new FakeTranslator(), (ControlTextKind.TemplateName, _formId));

        Assert.That((await PageRow(english.Id)).Text, Is.EqualTo("[en-US] Ny egenkontrol"));
    }

    [Test]
    public async Task Fill_TranslatorFails_KeepsEarlierTranslation()
    {
        await FillAll(new FakeTranslator());
        await ChangeDanishName("Ny egenkontrol");

        var result = await Fill(new FakeTranslator(fails: true), (ControlTextKind.TemplateName, _formId));

        Assert.That(result.Translated, Is.EqualTo(0));
        Assert.That(result.FellBackToDanish, Is.EqualTo(0), "an existing row is kept, not replaced by Danish");
        foreach (var target in _targets)
        {
            Assert.That((await PageRow(target.Id)).Text, Is.EqualTo($"[{Code(target)}] Egenkontrol"));
        }
    }

    [Test]
    public async Task Fill_OneLabelChanged_TranslatesOnlyThatLabel()
    {
        await FillAll(new FakeTranslator());
        var danishField = await MicrotingDbContext!.FieldTranslations.SingleAsync(x =>
            x.FieldId == _textFieldId && x.LanguageId == _danishId);
        danishField.Text = "Aflæsning (ny)";
        await danishField.Update(MicrotingDbContext);

        var translator = new FakeTranslator();
        var result = await Fill(translator, (ControlTextKind.FieldLabel, _textFieldId));

        Assert.That(translator.Calls.Select(x => x.Text).Distinct(), Is.EqualTo(new[] { "Aflæsning (ny)" }));
        Assert.That(translator.Calls, Has.Count.EqualTo(_targets.Count));
        Assert.That(result.Translated, Is.EqualTo(_targets.Count));
        foreach (var target in _targets)
        {
            Assert.That((await FieldRow(_textFieldId, target.Id)).Text, Is.EqualTo($"[{Code(target)}] Aflæsning (ny)"));
        }
    }

    [Test]
    public async Task Fill_NothingChanged_MakesNoTranslatorCall()
    {
        await FillAll(new FakeTranslator());

        var translator = new FakeTranslator();
        await Fill(translator);

        Assert.That(translator.Calls, Is.Empty);
    }

    [Test]
    public async Task Fill_EveryActiveLanguageGetsARow_ForNameFieldsAndOptions()
    {
        await FillAll(new FakeTranslator());

        foreach (var target in _targets)
        {
            Assert.That((await PageRow(target.Id)).Text, Is.EqualTo($"[{Code(target)}] Egenkontrol"));
            Assert.That(await MicrotingDbContext!.CheckListTranslations.CountAsync(x =>
                x.CheckListId == _pageId && x.LanguageId == target.Id), Is.EqualTo(1));
            Assert.That((await FieldRow(_selectFieldId, target.Id)).Text, Is.EqualTo($"[{Code(target)}] Tilstand"));
            foreach (var optionId in _optionIds)
            {
                Assert.That(await MicrotingDbContext.FieldOptionTranslations.CountAsync(x =>
                    x.FieldOptionId == optionId && x.LanguageId == target.Id), Is.EqualTo(1));
            }

            var form = await _core.ReadeForm(_formId, target);
            Assert.That(form, Is.Not.Null, $"the form reads in {target.LanguageCode}");
            Assert.That(form.Label, Is.EqualTo($"[{Code(target)}] Egenkontrol"));
        }
    }

    [Test]
    public async Task Fill_InactiveLanguage_GetsNoRow()
    {
        await FillAll(new FakeTranslator());

        Assert.That(await MicrotingDbContext!.CheckListTranslations.AnyAsync(x =>
            x.CheckListId == _formId && x.LanguageId == _inactive.Id), Is.False);
        Assert.That(await MicrotingDbContext.FieldTranslations.AnyAsync(x => x.LanguageId == _inactive.Id && x.FieldId == _textFieldId),
            Is.False);
    }
}
