#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// The SDK tag every template form carries, so the form is easy to spot in the host's lists. It is an ordinary SDK
/// <see cref="Tag"/>: no schema change, and the host shows and filters it as any other tag.
/// </summary>
internal static class ComplianceTemplateTag
{
    internal const string Name = "Compliance (ny)";

    /// <summary>
    /// Returns the id of the one live tag named <see cref="Name"/>. A tag with that name is reused (the lowest live
    /// id first, else the lowest removed one, which is revived); only when there is none is one created. Written
    /// through the SDK entity, as the SDK's own TagCreate does, so TagVersions is written too.
    /// </summary>
    internal static async Task<int> EnsureAsync(MicrotingDbContext sdkDb, CancellationToken ct)
    {
        var tag = await sdkDb.Tags
            .Where(x => x.Name == Name)
            .OrderBy(x => x.WorkflowState == Constants.WorkflowStates.Removed)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (tag == null)
        {
            tag = new Tag { Name = Name };
            await tag.Create(sdkDb).ConfigureAwait(false);
        }
        else if (tag.WorkflowState == Constants.WorkflowStates.Removed)
        {
            tag.WorkflowState = Constants.WorkflowStates.Created;
            await tag.Update(sdkDb).ConfigureAwait(false);
        }

        return tag.Id;
    }
}
