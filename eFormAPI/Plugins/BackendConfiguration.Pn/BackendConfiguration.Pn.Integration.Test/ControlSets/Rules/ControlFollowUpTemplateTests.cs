#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Part 4b's template side with the module on: Signature, ShowPdf (SOP) and info text fields are saved, a follow-up
/// rule may name a live worker tag and be urgent (an unknown group is refused on a save and on a draft publish
/// alike), and a ShowPdf field's PDF is uploaded, replaced, downloaded and removed.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpTemplateTests : ControlFollowUpTestBase
{
    private static ComplianceFieldRuleModel FollowUp(string actionValue) => new()
    {
        Condition = FieldRuleCondition.Equals, ConditionValue = "checked", Action = FieldRuleAction.CreateFollowUp,
        ActionValue = actionValue
    };

    private static ComplianceFieldRuleModel Reminder(string actionValue) => new()
    {
        Condition = FieldRuleCondition.Equals, ConditionValue = "unchecked", Action = FieldRuleAction.SendReminder,
        ActionValue = actionValue
    };

    /// <summary>A live worker tag (the tenant's worker is a member) and a tag without live members.</summary>
    private async Task<(int Live, int Empty)> GroupsAsync()
    {
        var propertyId = await SeedPropertyAsync("Gruppegården");
        var live = await SeedWorkerTagAsync("Driftsholdet", propertyId, SiteId);
        var empty = await SeedWorkerTagAsync("Tomt hold", propertyId);
        return (live, empty);
    }

    private async Task<ComplianceTemplateModel> TemplateAsync(int checkListId)
    {
        var templateId = await TemplateOfAsync(checkListId);
        return (await TemplatesAsync(x => x.GetAsync(templateId))).Model;
    }

    private static void AssertRefused(ComplianceRequestException? refusal, int status, string key, string because = "")
    {
        Assert.That(refusal, Is.Not.Null, because);
        Assert.That(refusal!.StatusCode, Is.EqualTo(status), because);
        Assert.That(refusal.ErrorKeys, Is.EqualTo(new[] { key }), because);
    }

    private async Task<IReadOnlyList<(FieldRuleAction, string?)>> StoredRulesAsync(int fieldId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.FieldRules.AsNoTracking()
                .Where(x => x.FieldId == fieldId && x.WorkflowState != Constants.WorkflowStates.Removed)
                .OrderBy(x => x.DisplayIndex)
                .ToListAsync())
            .Select(x => (x.Action, x.ActionValue)).ToList();
    }

    [Test]
    public async Task Update_SavesSignatureShowPdfNone_AndRuleOptions_UnknownGroupRefused()
    {
        var (live, empty) = await GroupsAsync();
        var (checkListId, fieldIds) = await SeedControlTemplateAsync(
            new TemplateFieldSeed(FieldTypes.CheckBox, "Utæt?", Rules:
                [FollowUp($"7;g={live};u=1"), Reminder("3")]),
            new TemplateFieldSeed(FieldTypes.Signature, "Underskrift", Required: true),
            new TemplateFieldSeed(FieldTypes.ShowPdf, "Vejledning"),
            new TemplateFieldSeed(FieldTypes.None, "Husk handsker"));

        var stored = await TemplateAsync(checkListId);
        Assert.That(stored.Fields.Select(x => (x.FieldType, x.Required)), Is.EqualTo(new[]
        {
            (FieldTypes.CheckBox, false), (FieldTypes.Signature, true), (FieldTypes.ShowPdf, false),
            (FieldTypes.None, false)
        }));
        Assert.That(stored.Fields.Select(x => x.Sop), Is.All.Null, "no SOP until one is uploaded");
        Assert.That(await StoredRulesAsync(fieldIds[0]), Is.EqualTo(new[]
        {
            (FieldRuleAction.CreateFollowUp, (string?)$"7;g={live};u=1"), (FieldRuleAction.SendReminder, "3")
        }));

        foreach (var unknown in new[] { empty, int.MaxValue })
        {
            var model = await TemplateAsync(checkListId);
            model.Texts.Single(x => x.LanguageId == DanishLanguageId).Name = "Omdøbt";
            model.Fields[0].Rules = [FollowUp($"5;g={unknown}")];
            AssertRefused(await Assert.ThrowsAsync<ComplianceRequestException>(() =>
                TemplatesAsync(x => x.UpdateAsync(model.Id, model))), 400, ComplianceTemplateErrors.RuleGroupUnknown,
                $"group {unknown}");
        }

        var after = await TemplateAsync(checkListId);
        Assert.That(after.Texts.Single(x => x.LanguageId == DanishLanguageId).Name, Is.EqualTo("Regelkontrol"),
            "nothing written");
        Assert.That(await StoredRulesAsync(fieldIds[0]), Has.Count.EqualTo(2), "the rules are kept");

        var reminderWithGroup = await TemplateAsync(checkListId);
        reminderWithGroup.Fields[0].Rules = [Reminder($"3;g={live}")];
        AssertRefused(await Assert.ThrowsAsync<ComplianceRequestException>(() =>
                TemplatesAsync(x => x.UpdateAsync(reminderWithGroup.Id, reminderWithGroup))), 400,
            ComplianceTemplateErrors.RuleOptionsOnlyForFollowUp);
    }

    [Test]
    public async Task Publish_DraftWithUnknownGroup_Refused_DraftKept()
    {
        var (live, empty) = await GroupsAsync();
        var (checkListId, fieldIds) = await SeedControlTemplateAsync(
            new TemplateFieldSeed(FieldTypes.CheckBox, "Utæt?", Rules: [FollowUp($"7;g={live}")]));
        var templateId = await TemplateOfAsync(checkListId);

        var draft = await TemplateAsync(checkListId);
        draft.Fields[0].Rules = [FollowUp($"2;g={empty};u=1")];
        Assert.That((await DraftsAsync(x => x.SaveDraftAsync(templateId, draft))).Success, Is.True,
            "a draft is stored unvalidated, as today");

        AssertRefused(await Assert.ThrowsAsync<ComplianceRequestException>(() =>
            DraftsAsync(x => x.PublishAsync(templateId))), 400, ComplianceTemplateErrors.RuleGroupUnknown);
        Assert.That((await DraftsAsync(x => x.GetDraftAsync(templateId))).Model, Is.Not.Null, "the draft is kept");
        Assert.That(await StoredRulesAsync(fieldIds[0]),
            Is.EqualTo(new[] { (FieldRuleAction.CreateFollowUp, (string?)$"7;g={live}") }), "nothing published");

        // The same draft with a live group publishes.
        draft.Fields[0].Rules = [FollowUp($"2;g={live};u=1")];
        await DraftsAsync(x => x.SaveDraftAsync(templateId, draft));
        Assert.That((await DraftsAsync(x => x.PublishAsync(templateId))).Success, Is.True);
        Assert.That(await StoredRulesAsync(fieldIds[0]),
            Is.EqualTo(new[] { (FieldRuleAction.CreateFollowUp, (string?)$"2;g={live};u=1") }));
    }

    // ------------------------------------------------------------------ SOP

    /// <summary>The SOP service as DI builds it, with an in-memory store instead of the SDK's bucket.</summary>
    private async Task<(ComplianceTemplateSopService Sut, ConcurrentDictionary<string, byte[]> Stored)> SopAsync()
    {
        var stored = new ConcurrentDictionary<string, byte[]>();
        var core = await RequestAsync((IEFormCoreService x) => Task.FromResult(x));
        var sut = new ComplianceTemplateSopService(CreateFreshBackendConfigurationDbContext(), core)
        {
            StorageEnabledAsync = _ => Task.FromResult(true),
            PutFileAsync = async (_, path, name) => stored[name] = await File.ReadAllBytesAsync(path),
            GetFileAsync = (_, name) => Task.FromResult<Stream>(new MemoryStream(stored[name]))
        };
        return (sut, stored);
    }

    private static byte[] Pdf(string text) => Encoding.ASCII.GetBytes("%PDF-1.4\n" + text + "\n%%EOF");

    private static string Md5(byte[] bytes) => Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();

    private async Task<List<string?>> HashesAsync(int fieldId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await sdk.FieldTranslations.AsNoTracking()
            .Where(x => x.FieldId == fieldId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.DefaultValue).ToListAsync();
    }

    [Test]
    public async Task Sop_TenantWithoutS3_UploadRefused_NothingWritten()
    {
        var (checkListId, fieldIds) = await SeedControlTemplateAsync(
            new TemplateFieldSeed(FieldTypes.ShowPdf, "Vejledning"));
        var templateId = await TemplateOfAsync(checkListId);
        var pdf = Pdf("uden lager");

        // The service as the plugin registers it, on the test tenant, whose SDK has s3Enabled = false.
        AssertRefused(await Assert.ThrowsAsync<ComplianceRequestException>(() =>
                RequestAsync((IComplianceTemplateSopService x) =>
                    x.UploadAsync(templateId, fieldIds[0], new MemoryStream(pdf), "Vejledning.pdf"))), 400,
            ComplianceTemplateErrors.SopStorageUnavailable);

        Assert.That(await HashesAsync(fieldIds[0]), Is.All.Null, "no hash written");
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var hash = Md5(pdf);
        Assert.That(await sdk.UploadedDatas.CountAsync(x => x.Checksum == hash), Is.EqualTo(0), "no upload row");
        Assert.That((await TemplateAsync(checkListId)).Fields[0].Sop, Is.Null);
    }

    [Test]
    public async Task Sop_UploadReplaceDelete_HashOnEveryTranslation_NonPdfRefused_LockedTemplate404()
    {
        var (checkListId, fieldIds) = await SeedControlTemplateAsync(
            new TemplateFieldSeed(FieldTypes.ShowPdf, "Vejledning"),
            new TemplateFieldSeed(FieldTypes.Text, "Bemærkning"));
        var templateId = await TemplateOfAsync(checkListId);
        var (pdfField, textField) = (fieldIds[0], fieldIds[1]);
        var (sut, stored) = await SopAsync();
        Assert.That(await HashesAsync(pdfField), Has.Count.GreaterThan(1), "arrange: the field has several languages");

        // Upload: the hash on every translation, the file stored as "<hash>.pdf".
        var first = Pdf("første");
        var uploaded = await sut.UploadAsync(templateId, pdfField, new MemoryStream(first), "Vejledning.pdf");
        Assert.That(uploaded.Success, Is.True, uploaded.Message);
        Assert.That(uploaded.Model.FileName, Is.EqualTo("Vejledning.pdf"));
        var firstHash = Md5(first);
        Assert.That(await HashesAsync(pdfField), Is.All.EqualTo(firstHash));
        Assert.That(stored[$"{firstHash}.pdf"], Is.EqualTo(first));
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            var row = await sdk.UploadedDatas.AsNoTracking().Where(x => x.Checksum == firstHash).SingleAsync();
            Assert.That((row.FileName, row.Extension, ComplianceTemplateSopService.OriginalFileNameOf(row)),
                Is.EqualTo(($"{firstHash}.pdf", ".pdf", "Vejledning.pdf")));
        }

        var sop = (await TemplateAsync(checkListId)).Fields[0].Sop;
        Assert.That(sop?.FileName, Is.EqualTo("Vejledning.pdf"));
        Assert.That(sop?.UploadedAt, Is.Not.Null);
        var preview = (await TemplatesAsync(x => x.PreviewAsync(templateId, DanishLanguageId))).Model;
        Assert.That(preview.Select(x => x.HasSop), Is.EqualTo(new bool?[] { true, null }));

        var download = await sut.DownloadAsync(templateId, pdfField);
        using (var copy = new MemoryStream())
        {
            await download.Content.CopyToAsync(copy);
            Assert.That((copy.ToArray(), download.FileName), Is.EqualTo((first, "Vejledning.pdf")));
        }

        // A copied template gets no SOP: the copy is a new field.
        var copied = await TemplatesAsync(x => x.CopyAsync(templateId, new ComplianceTemplateCopyModel()));
        Assert.That((await TemplatesAsync(x => x.GetAsync(copied.Model))).Model.Fields[0].Sop, Is.Null);

        // Replace: the new hash everywhere, the old file stays.
        var second = Pdf("anden");
        await sut.UploadAsync(templateId, pdfField, new MemoryStream(second), @"C:\Mapper\Ny vejledning.pdf");
        Assert.That(await HashesAsync(pdfField), Is.All.EqualTo(Md5(second)));
        Assert.That(stored.Keys, Is.EquivalentTo(new[] { $"{firstHash}.pdf", $"{Md5(second)}.pdf" }));
        Assert.That((await TemplateAsync(checkListId)).Fields[0].Sop?.FileName, Is.EqualTo("Ny vejledning.pdf"));

        // Not a PDF, empty, or over 20 MB: 400, nothing changed.
        var tooBig = new byte[ComplianceTemplateSopService.MaxBytes + 1];
        "%PDF-"u8.CopyTo(tooBig);
        foreach (var bad in new[] { Encoding.ASCII.GetBytes("GIF89a"), Array.Empty<byte>(), tooBig })
        {
            AssertRefused(await Assert.ThrowsAsync<ComplianceRequestException>(() =>
                    sut.UploadAsync(templateId, pdfField, new MemoryStream(bad), "x.pdf")), 400,
                ComplianceTemplateErrors.SopNotPdf, $"{bad.Length} bytes");
        }

        Assert.That(await HashesAsync(pdfField), Is.All.EqualTo(Md5(second)));

        // Not a ShowPdf field of the template, or no such template: 404.
        Assert.That(await StatusOfAsync(() => sut.UploadAsync(templateId, textField, new MemoryStream(first), "x.pdf")),
            Is.EqualTo(404));
        Assert.That(await StatusOfAsync(() => sut.UploadAsync(copied.Model, pdfField, new MemoryStream(first), "x.pdf")),
            Is.EqualTo(404), "a field of another template");
        Assert.That(await StatusOfAsync(() => sut.DownloadAsync(int.MaxValue, pdfField)), Is.EqualTo(404));

        // Delete: no hash anywhere, no download, no SOP; the stored files stay.
        Assert.That((await sut.DeleteAsync(templateId, pdfField)).Success, Is.True);
        Assert.That(await HashesAsync(pdfField), Is.All.Null);
        Assert.That(await StatusOfAsync(() => sut.DownloadAsync(templateId, pdfField)), Is.EqualTo(404));
        Assert.That((await TemplateAsync(checkListId)).Fields[0].Sop, Is.Null);
        Assert.That(stored, Has.Count.EqualTo(2));

        // A locked template: 404 on every route.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.Id == templateId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsLocked, true));
        }

        Assert.That(await StatusOfAsync(() => sut.UploadAsync(templateId, pdfField, new MemoryStream(first), "x.pdf")),
            Is.EqualTo(404));
        Assert.That(await StatusOfAsync(() => sut.DownloadAsync(templateId, pdfField)), Is.EqualTo(404));
        Assert.That(await StatusOfAsync(() => sut.DeleteAsync(templateId, pdfField)), Is.EqualTo(404));
        Assert.That(await HashesAsync(pdfField), Is.All.Null);
    }
}
