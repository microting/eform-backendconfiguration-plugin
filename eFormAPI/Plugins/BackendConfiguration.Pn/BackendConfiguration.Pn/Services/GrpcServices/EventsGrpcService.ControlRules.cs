#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ControlRules;
using Microsoft.Extensions.Logging;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Services.GrpcServices;

/// <summary>
/// Part 4b, answer rules (capability "field_rules"): the fields of control-template forms gain unit, limits,
/// decimals, rules and two markers (<see cref="ControlFieldWire"/>). Everything here starts from
/// <c>controlFormFields</c>: without it (fixtures that build this class directly) every field is sent as today.
/// </summary>
public partial class EventsGrpcService
{
    /// <summary>The capability GetServerInfo appends while the compliance module is on.</summary>
    internal const string FieldRulesCapability = "field_rules";

    private static readonly IReadOnlyDictionary<int, string> NoRuleStamps = new Dictionary<int, string>();

    /// <summary>
    /// What ListChanges folds into the row hash of a control occurrence: the switch, and with it on the stamp of
    /// each control form (<see cref="IControlFormFields.ReadRuleStampsAsync"/>). Off, no stamp: the hashes are
    /// today's.
    /// </summary>
    private sealed record ControlRulesState(bool SwitchedOn, IReadOnlyDictionary<int, string> Stamps);

    /// <summary>
    /// Whether GetServerInfo lists <see cref="FieldRulesCapability"/>: only with the facts service and the switch on.
    /// A failed switch read answers as today.
    /// </summary>
    private async Task<bool> AdvertisesFieldRulesAsync(CancellationToken ct)
    {
        if (controlFormFields == null)
        {
            return false;
        }

        try
        {
            return await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e,
                "EventsGrpcService.GetServerInfo: could not read the compliance module switch; answering without {Capability}",
                FieldRulesCapability);
            return false;
        }
    }

    /// <summary>The capability GetServerInfo appends while the logbook switch is on (L3).</summary>
    internal const string LogbooksCapability = "logbooks";

    /// <summary>
    /// Whether GetServerInfo lists <see cref="LogbooksCapability"/>: only with the facts service (a logbook's fields
    /// carry the field_rules extensions) and <see cref="LogbooksSwitch"/> on. A failed read answers without it.
    /// </summary>
    private async Task<bool> AdvertisesLogbooksAsync(CancellationToken ct)
    {
        if (controlFormFields == null)
        {
            return false;
        }

        try
        {
            return await LogbooksSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e,
                "EventsGrpcService.GetServerInfo: could not read the logbook switch; answering without {Capability}",
                LogbooksCapability);
            return false;
        }
    }

    /// <summary>
    /// What UploadPhoto asks, lazily, when a client's field id is no Picture field of the case: true only with the
    /// facts service, the switch on and the case's form a control-template form, and then a Signature field of the
    /// form takes the upload. A failed read answers false: refused as today.
    /// </summary>
    private async Task<bool> AcceptsSignatureUploadAsync(int? rootCheckListId, CancellationToken ct)
    {
        if (controlFormFields == null || rootCheckListId is not > 0)
        {
            return false;
        }

        try
        {
            return await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false)
                   && await controlFormFields.IsControlFormAsync(rootCheckListId.Value, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e,
                "EventsGrpcService.UploadPhoto: could not read whether form {CheckListId} takes a signature; refusing as today",
                rootCheckListId);
            return false;
        }
    }

    /// <summary>
    /// The switch and, with it on, the stamps of the given forms that are control templates: one switch read and
    /// at most two stamp queries for the whole RPC. Null without the facts service, or when a read fails (the
    /// hashes are then today's, and the next call that reads the state sends the fields again).
    /// </summary>
    private async Task<ControlRulesState?> ReadControlRulesStateAsync(IEnumerable<int> eformIds,
        CancellationToken ct)
    {
        if (controlFormFields == null)
        {
            return null;
        }

        try
        {
            if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
            {
                return new ControlRulesState(false, NoRuleStamps);
            }

            var ids = eformIds.Where(x => x > 0).Distinct().ToList();
            return new ControlRulesState(true,
                await controlFormFields.ReadRuleStampsAsync(ids, ct).ConfigureAwait(false));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e,
                "EventsGrpcService.ListChanges: could not read the rules state of the control forms; hashing as without rules");
            return null;
        }
    }

    /// <summary>
    /// The row hash of a ListChanges occurrence: today's, except for an occurrence of a control form while the
    /// switch is on, whose hash also covers its form's stamp. So a switch turned on or off, or a template saved,
    /// changes the hash and the next incremental call reads and sends the fields again.
    /// </summary>
    private static ulong RowHashWithRules(ulong rowHash, int eformId, ControlRulesState? state)
    {
        if (state is not { SwitchedOn: true } || !state.Stamps.TryGetValue(eformId, out var stamp))
        {
            return rowHash;
        }

        var text = string.Create(CultureInfo.InvariantCulture, $"{rowHash:x16}|field_rules|{stamp}");
        return BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>
    /// The answer rules of a done round (<see cref="IControlRuleRunner"/>), after the completion or its replay is
    /// written. Without the runner nothing runs. <see cref="CancellationToken.None"/>: the completion is already
    /// written, and a client that disconnects must not cut the hits in half. A runner that throws anyway is logged
    /// with identifiers only; the completion stands.
    /// </summary>
    private async Task RunControlRulesAsync(int caseId, int complianceId)
    {
        if (controlRuleRunner == null)
        {
            return;
        }

        try
        {
            await controlRuleRunner.RunAsync(new ControlRuleRun(caseId, complianceId, ControlHitSource.App),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogError(e,
                "CompleteEvent: the control rule run of case {CaseId} (compliance {ComplianceId}) failed; "
                + "the completion stands", caseId, complianceId);
        }
    }

    /// <summary>The comment of a case's envelope (<c>Case.Custom</c>), or null.</summary>
    internal static string? CommentTextOf(string? customJson) =>
        TryParseEnvelope(customJson ?? string.Empty)?.EventComment?.Text;

    /// <summary>
    /// The one enrichment of an RPC, over every field list it built. Switch on: one facts read for the distinct
    /// field ids, and <see cref="ControlFieldWire.Apply"/> on each control field. Switch off (I1): only a Signature
    /// field sent required is looked up (membership only, no rules), and relaxed when it belongs to a control
    /// form; with none (every form saved before 4b) nothing is read. A failed read leaves the fields as today: the
    /// list never fails because of rules. <paramref name="switchedOn"/> is the switch when the RPC has read it.
    /// </summary>
    private async Task EnrichControlFieldsAsync(IEnumerable<IList<FormField>> fieldLists, int languageId,
        bool? switchedOn = null, CancellationToken ct = default)
    {
        if (controlFormFields == null)
        {
            return;
        }

        var lists = fieldLists.ToList();
        if (lists.All(x => x.Count == 0))
        {
            return;
        }

        try
        {
            var on = switchedOn ?? await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false);
            var candidates = lists.SelectMany(x => x)
                .Where(x => on || (x.Required && x.FieldType == FieldTypes.Signature))
                .ToList();
            if (candidates.Count == 0)
            {
                return;
            }

            var facts = await controlFormFields
                .ReadAsync(candidates.Select(x => x.Id).Distinct().ToList(), languageId, withRules: on, ct)
                .ConfigureAwait(false);
            foreach (var field in candidates)
            {
                if (!facts.TryGetValue(field.Id, out var fact))
                {
                    continue;
                }

                if (on)
                {
                    ControlFieldWire.Apply(field, fact);
                }
                else
                {
                    ControlFieldWire.Relax(field);
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e,
                "EventsGrpcService: could not read the control fields of the forms; the fields are sent without rules");
        }
    }
}
