namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Services.FieldFrequency;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Every recorded test of <see cref="FieldFrequencyBaselineTests"/> once more, with the real
/// <see cref="IRoundFieldsService"/> registered, so every service that takes it gets it. The tasks there have no
/// frequency, so the results must equal the same recordings: nothing changes for such a task. Never rewrite
/// recordings from this class; it shares them with the class it inherits.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyBaselineWithServiceTests : FieldFrequencyBaselineTests
{
    protected override void AddServices(IServiceCollection services) => services.AddRoundFields();
}

/// <summary>The same for <see cref="FieldFrequencyReportBaselineTests"/>.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyReportBaselineWithServiceTests : FieldFrequencyReportBaselineTests
{
    protected override void AddServices(IServiceCollection services) => services.AddRoundFields();
}

internal static class RoundFieldsRegistration
{
    /// <summary>The real round fields service, as the plugin registers it.</summary>
    public static void AddRoundFields(this IServiceCollection services) =>
        services.AddTransient<IRoundFieldsService, RoundFieldsService>();
}
