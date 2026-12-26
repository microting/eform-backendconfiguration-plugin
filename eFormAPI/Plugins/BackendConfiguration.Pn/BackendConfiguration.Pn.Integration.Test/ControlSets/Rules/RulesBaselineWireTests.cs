#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Part 4b's wire with the module off (never set, or turned off): every read equals Task 0's recordings
/// (TestData/RulesBaseline), with the facts service in place. The one exception (I1): a required Signature field of
/// a control-template form is sent not required, so no app stalls on it; nothing else is added, and an ordinary
/// form's Signature field stays required. Checked by <see cref="PartFourTableGuard"/>: no part 4 table is read.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class RulesBaselineWireTests : ControlFollowUpTestBase
{
    private const string Folder = "RulesBaseline";

    [Test]
    public async Task SwitchOff_ListEventsGetEventListChangesGetServerInfo_EqualRecordings()
    {
        var (propertyId, day, template, ordinary) = await SeedRulesBaselineAsync();
        var rounds = new Dictionary<string, SeededRound> { ["template"] = template, ["ordinary"] = ordinary };

        // Never set, then turned off: both are "off".
        foreach (var turnedOff in new[] { false, true })
        {
            if (turnedOff) await SwitchOffAsync();
            foreach (var (form, round) in rounds)
            {
                await RecordAsync(ProtoJson(await ListEventsFieldsAsync(propertyId, day, round)), Folder,
                    $"ListEvents_Fields_{form}");
                await RecordAsync(ProtoJson(await GetEventFieldsAsync(day, round)), Folder,
                    $"GetEvent_Fields_{form}");
                await RecordAsync(ProtoJson(await ListChangesFieldsAsync(day, round)), Folder,
                    $"ListChanges_Fields_{form}");
            }

            var info = await (await EventsSutAsync(SiteId)).GetServerInfo(new GetServerInfoRequest(),
                new AdhocCallContext());
            await RecordAsync(ProtoJson(info), Folder, "GetServerInfo");
        }
    }

    /// <summary>I1, in ListEvents and in ListChanges' own read.</summary>
    [Test]
    public async Task SwitchOff_ControlFormRequiredSignature_SentNotRequired_NothingElseAdded()
    {
        TemplateFieldSeed[] shapes =
        [
            new(FieldTypes.Number, "Temperatur", Required: true, Unit: "°C", Min: "2", Max: "8", Decimals: 1,
                Rules:
                [
                    new ComplianceFieldRuleModel
                        { Condition = FieldRuleCondition.AboveMax, Action = FieldRuleAction.RequirePhoto }
                ]),
            new(FieldTypes.Signature, "Underskrift", Required: true),
            // Shown every week, so the control is weekly, as SeedControlRoundAsync needs it.
            new(FieldTypes.Text, "Bemærkning", Required: true, FrequencyUnit: FieldFrequencyUnit.Week,
                FrequencyEvery: 1)
        ];
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync("Underskriftsgården");
        var (day, control) = await SeedControlRoundAsync(propertyId, "Hold Underskrift", shapes);
        var ordinary = await SeedOrdinaryRoundAsync(propertyId, day, shapes);
        await NeverSwitchedOnAsync();

        foreach (var (read, fields) in new[]
                 {
                     ("ListEvents", await ListEventsFieldsAsync(propertyId, day, control)),
                     ("ListChanges", await ListChangesFieldsAsync(day, control))
                 })
        {
            Assert.That(fields.Select(x => (x.FieldType, x.Required)), Is.EqualTo(new[]
            {
                (FieldTypes.Number, true), (FieldTypes.Signature, false), (FieldTypes.Text, true)
            }), $"{read}: only the Signature field is relaxed");
            foreach (var field in fields)
            {
                Assert.That(field.HasUnit || field.HasMinValue || field.HasMaxValue || field.HasDecimals
                            || field.HasControl || field.HasRulesRequired || field.Rules.Count > 0, Is.False,
                    $"{read}: nothing of fields 10-16 on {field.Label}");
            }
        }

        foreach (var (read, fields) in new[]
                 {
                     ("ListEvents", await ListEventsFieldsAsync(propertyId, day, ordinary)),
                     ("ListChanges", await ListChangesFieldsAsync(day, ordinary))
                 })
        {
            var signature = fields.Single(x => x.FieldType == FieldTypes.Signature);
            Assert.That(signature.Required, Is.True, $"{read}: an ordinary form's Signature field stays required");
            Assert.That(fields.Any(x => x.HasControl || x.HasRulesRequired || x.HasUnit), Is.False, read);
        }
    }
}
