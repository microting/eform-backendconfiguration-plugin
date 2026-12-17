#nullable enable
namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>Shared by the compliance template fixtures.</summary>
internal static class ComplianceTemplateTestKit
{
    /// <summary>Empties the compliance template tables (FK order; folders are a self-referencing tree).</summary>
    internal static async Task CleanAsync(BackendConfigurationPnDbContext db)
    {
        await db.ControlTranslationEdits.ExecuteDeleteAsync();
        await db.ControlTemplateFields.ExecuteDeleteAsync();
        await db.FieldRules.ExecuteDeleteAsync();
        await db.ControlTemplates.ExecuteDeleteAsync();
        await db.ControlFolders.ExecuteUpdateAsync(s => s.SetProperty(x => x.ParentId, (int?)null));
        await db.ControlFolders.ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
    }

    /// <summary>The HTTP status of the refusal the call is expected to throw.</summary>
    internal static async Task<int> StatusOfAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ComplianceRequestException e)
        {
            return e.StatusCode;
        }

        Assert.Fail("expected a refusal");
        return 0;
    }
}
