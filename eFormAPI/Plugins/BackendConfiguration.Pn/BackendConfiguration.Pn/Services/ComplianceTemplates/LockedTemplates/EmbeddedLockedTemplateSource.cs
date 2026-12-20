#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ControlRules;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;

/// <summary>
/// Reads the embedded files Resources/ComplianceTemplates/*.json, one template per file, ordered by resource name.
/// Enums are written by name. A list left out of a file is empty. The files are read once per process.
/// A rule's <c>"urgent": true</c> is allowed on CreateFollowUp only and is folded into its ActionValue (";u=1");
/// anywhere else the file fails to load. A locked template names no group.
/// </summary>
public sealed class EmbeddedLockedTemplateSource : ILockedTemplateSource
{
    internal const string ResourcePrefix = "BackendConfiguration.Pn.Resources.ComplianceTemplates.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Lazy<IReadOnlyList<LockedTemplateDefinition>> Definitions = new(Read);

    public IReadOnlyList<LockedTemplateDefinition> Load() => Definitions.Value;

    private static IReadOnlyList<LockedTemplateDefinition> Read()
    {
        var assembly = typeof(EmbeddedLockedTemplateSource).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(x => x.StartsWith(ResourcePrefix, StringComparison.Ordinal) &&
                        x.EndsWith(".json", StringComparison.Ordinal))
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(name =>
            {
                using var stream = assembly.GetManifestResourceStream(name)
                                   ?? throw new InvalidOperationException($"Resource {name} is missing");
                return Normalize(Parse(stream, name));
            })
            .ToList();
    }

    internal static LockedTemplateDefinition Parse(Stream stream, string name) =>
        JsonSerializer.Deserialize<LockedTemplateDefinition>(stream, JsonOptions)
        ?? throw new InvalidOperationException($"Locked template {name} is empty");

    internal static LockedTemplateDefinition Normalize(LockedTemplateDefinition definition) => definition with
    {
        FolderPath = definition.FolderPath ?? [],
        Fields = (definition.Fields ?? []).Select(field => field with
        {
            Options = field.Options ?? [],
            Rules = (field.Rules ?? []).Select(rule => FoldUrgent(definition.Key, field.Key, rule)).ToList()
        }).ToList()
    };

    /// <summary>
    /// A copy of the rule with <see cref="ComplianceFieldRuleModel.Urgent"/> folded into the ActionValue. A rule that
    /// names a group ("g=") fails the load: a locked template is shipped to every tenant, and a worker tag id is one
    /// tenant's.
    /// </summary>
    private static ComplianceFieldRuleModel FoldUrgent(string template, string field, ComplianceFieldRuleModel rule)
    {
        var actionValue = rule.ActionValue;
        if (RuleActionValue.TryParse(actionValue, out var named) && named.WorkerTagId != null)
        {
            throw new InvalidOperationException(
                $"Locked template {template}: field {field} names a group; a locked template names no group");
        }

        if (rule.Urgent == true)
        {
            if (rule.Action != FieldRuleAction.CreateFollowUp)
            {
                throw new InvalidOperationException(
                    $"Locked template {template}: field {field} has \"urgent\" on a {rule.Action} rule; only a follow-up can be urgent");
            }

            if (!RuleActionValue.TryParse(actionValue, out var value))
            {
                throw new InvalidOperationException(
                    $"Locked template {template}: field {field} has an urgent follow-up without valid days");
            }

            actionValue = (value with { Urgent = true }).Format();
        }

        return new ComplianceFieldRuleModel
        {
            Condition = rule.Condition, ConditionValue = rule.ConditionValue, Action = rule.Action,
            ActionValue = actionValue
        };
    }
}
