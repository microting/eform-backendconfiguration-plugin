#nullable enable
using System.Reflection;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Live sync phase 1: every method of the Adhoc service interfaces is classified as signalled or not by its decorator,
/// so a new write cannot be added without deciding whether it sends a live hint.
/// </summary>
[TestFixture]
public class AdhocWriteSignalGuardTests
{
    private static IEnumerable<TestCaseData> Cases()
    {
        yield return new TestCaseData(typeof(IBackendConfigurationAdhocService),
                SignallingAdhocService.SignalledMethods, SignallingAdhocService.NotSignalledMethods)
            .SetName("AdhocWriteSignalGuard_AdhocService");
        yield return new TestCaseData(typeof(IAdhocFolderService),
                SignallingAdhocFolderService.SignalledMethods, SignallingAdhocFolderService.NotSignalledMethods)
            .SetName("AdhocWriteSignalGuard_FolderService");
    }

    [TestCaseSource(nameof(Cases))]
    public void Every_interface_method_is_classified_exactly_once(Type contract, IReadOnlySet<string> signalled,
        IReadOnlySet<string> notSignalled)
    {
        var methods = contract.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name)
            .ToHashSet();

        Assert.Multiple(() =>
        {
            foreach (var name in methods)
            {
                Assert.That(signalled.Contains(name) ^ notSignalled.Contains(name), Is.True,
                    $"{contract.Name}.{name} must be in exactly one of SignalledMethods / NotSignalledMethods");
            }

            Assert.That(signalled.Concat(notSignalled).Except(methods), Is.Empty,
                $"names classified for {contract.Name} that it does not declare");
        });
    }
}
