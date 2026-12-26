#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The shared-areas setting (6a: the setting and its read only): on only while the compliance module is on and its
/// own live row reads <c>true</c>; missing, removed or unparsable means off. The cases share one database, so they
/// run one after another.
/// </summary>
[NonParallelizable]
[TestFixture]
public class SharedAreasSwitchTests : SharedAreasTestBase
{
    [TestCase("missing", ExpectedResult = false)]
    [TestCase("true, module off", ExpectedResult = false)]
    [TestCase("true, module on", ExpectedResult = true)]
    [TestCase("TRUE, module on", ExpectedResult = true)]
    [TestCase("removed row, module on", ExpectedResult = false)]
    [TestCase("yes, module on", ExpectedResult = false)]
    public async Task<bool> Switch_Cases(string state)
    {
        Assert.That(SharedAreasSwitch.SettingName, Is.EqualTo(SharedAreasSettingName));
        await SetSettingAsync(ComplianceModuleSwitch.SettingName, state.EndsWith("module on") ? "true" : "false");
        switch (state)
        {
            case "missing":
                await SetSettingAsync(SharedAreasSettingName, null);
                break;
            case "removed row, module on":
                await SetSettingAsync(SharedAreasSettingName, "true");
                await using (var db = CreateFreshBackendConfigurationDbContext())
                {
                    await db.PluginConfigurationValues.Where(x => x.Name == SharedAreasSettingName)
                        .ExecuteUpdateAsync(x => x.SetProperty(v => v.WorkflowState, Constants.WorkflowStates.Removed));
                }

                break;
            default:
                await SetSettingAsync(SharedAreasSettingName, state.Split(',')[0]);
                break;
        }

        await using var read = CreateFreshBackendConfigurationDbContext();
        return await SharedAreasSwitch.IsEnabledAsync(read);
    }
}
