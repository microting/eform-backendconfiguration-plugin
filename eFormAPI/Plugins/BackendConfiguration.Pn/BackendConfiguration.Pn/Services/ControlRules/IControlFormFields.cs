#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>The facts of the fields of control-template forms: what a field needs on the wire and in a rule run.</summary>
public interface IControlFormFields
{
    /// <summary>
    /// The facts of the given SDK field ids that belong to a control-template form (field, its page, the page's
    /// root CheckListId in ControlTemplates, in any state); every other id is absent. Option keys are those the
    /// wire sends in <paramref name="languageId"/>, in the wire's order. Without <paramref name="withRules"/> only
    /// the membership and the field's own facts are read: no options, no rules. Three queries at most.
    /// </summary>
    Task<IReadOnlyDictionary<int, ControlFieldFacts>> ReadAsync(IReadOnlyCollection<int> fieldIds, int languageId,
        bool withRules = true, CancellationToken ct = default);

    /// <summary>
    /// A stamp of what the wire sends of each of the given forms that is a control-template form (its rules, its
    /// fields, their options and option texts): it changes whenever a save changes one of them. Every other form
    /// is absent. Two queries at most, whatever the number of forms.
    /// </summary>
    Task<IReadOnlyDictionary<int, string>> ReadRuleStampsAsync(IReadOnlyCollection<int> checkListIds,
        CancellationToken ct = default);

    /// <summary>
    /// Whether the SDK form <paramref name="checkListId"/> is a control-template form: its CheckListId is in
    /// ControlTemplates, in any state, as for <see cref="ReadAsync"/>. One query; none for 0 or less.
    /// </summary>
    Task<bool> IsControlFormAsync(int checkListId, CancellationToken ct = default);
}
