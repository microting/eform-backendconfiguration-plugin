#nullable enable
namespace BackendConfiguration.Pn.Integration.Test;

using System.Diagnostics;
using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using NSubstitute;

/// <summary>
/// A tenant with the compliance module off (as every tenant is today) reaches none of the folder and template
/// routes: each answers 404 from <see cref="ComplianceModuleFilter"/>, and the request never touches the SDK. These
/// tests never write the flag.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleBaselineTemplatesTests : ComplianceModuleTestBase
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module/";

    /// <summary>The routes of Task 6: (HTTP method, template under the module's root).</summary>
    private static readonly (string Method, string Template)[] Routes =
    [
        ("GET", "folders"), ("POST", "folders"), ("PUT", "folders/{id:int}"), ("DELETE", "folders/{id:int}"),
        ("GET", "templates"), ("GET", "templates/{id:int}"), ("POST", "templates"), ("PUT", "templates/{id:int}"),
        ("POST", "templates/{id:int}/copy"), ("DELETE", "templates/{id:int}"), ("GET", "templates/{id:int}/preview"),
        ("GET", "field-types")
    ];

    private static readonly Type[] Controllers = [typeof(ComplianceFoldersController), typeof(ComplianceTemplatesController)];

    private static IEnumerable<(MethodInfo Action, string Method, string Template)> Actions() =>
        Controllers.SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .SelectMany(a => a.HttpMethods.Select(method => (m, method, a.Template ?? ""))));

    [Test]
    public void EveryRoute_IsOneActionUnderTheModuleRoot()
    {
        foreach (var controller in Controllers)
        {
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo(Prefix.TrimEnd('/')));
        }

        Assert.That(Actions().Select(x => (x.Method, x.Template)), Is.EquivalentTo(Routes));
    }

    [Test]
    public async Task EveryFolderAndTemplateRoute_Answers404()
    {
        using var counter = new SdkCommandCounter(ConnectionStringFor("420_SDK"));
        foreach (var (action, method, template) in Actions())
        {
            var (result, reached) = await RequestAsync(action, new SpyCoreService());
            Assert.That(result, Is.InstanceOf<NotFoundResult>(), $"{method} {template}");
            Assert.That(reached, Is.False, $"{method} {template}: the action did not run");
        }

        Assert.That(await IsOnAsync(), Is.False, "the module stayed off");
    }

    [Test]
    public async Task NoSdkQuery_WhenOff()
    {
        using var counter = new SdkCommandCounter(ConnectionStringFor("420_SDK"));
        // Control: the counter sees an SDK query of this fixture's database.
        await using (var sdk = (await GetCore()).DbContextHelper.GetDbContext())
        {
            await sdk.Languages.CountAsync();
        }

        Assert.That(counter.Count, Is.GreaterThan(0), "arrange: the counter counts SDK commands");
        counter.Reset();

        var core = new SpyCoreService();
        foreach (var (action, method, template) in Actions())
        {
            await RequestAsync(action, core);
            Assert.That(counter.Count, Is.EqualTo(0), $"{method} {template}");
        }

        Assert.That(core.Calls, Is.EqualTo(0), "the SDK core was never asked for");
    }

    /// <summary>
    /// One request as MVC runs it once routing has picked the action: the controller is built from the request's
    /// services, then <see cref="ComplianceModuleFilter"/> runs, and the action only if the filter lets it.
    /// </summary>
    private async Task<(IActionResult? Result, bool Reached)> RequestAsync(MethodInfo action, IEFormCoreService core)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateFreshBackendConfigurationDbContext());
        services.AddSingleton(core);
        services.AddSingleton(Substitute.For<IBackendConfigurationLocalizationService>());
        services.AddTransient<IComplianceFormWriter, ComplianceFormWriter>();
        services.AddTransient<ITemplateTranslationFiller>(sp =>
            new TemplateTranslationFiller(sp, NullLogger<TemplateTranslationFiller>.Instance));
        services.AddTransient<IComplianceFolderService, ComplianceFolderService>();
        services.AddTransient<IComplianceTemplateService, ComplianceTemplateService>();
        services.AddScoped<ComplianceModuleFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var controller = (Controller)ActivatorUtilities.CreateInstance(scope.ServiceProvider, action.DeclaringType!);
        var actionContext = new ActionContext(httpContext, new RouteData(),
            new ControllerActionDescriptor { MethodInfo = action, ControllerTypeInfo = action.DeclaringType!.GetTypeInfo() });
        controller.ControllerContext = new ControllerContext(actionContext);
        var context = new ActionExecutingContext(actionContext, new List<IFilterMetadata>(),
            new Dictionary<string, object?>(), controller);

        var reached = false;
        await scope.ServiceProvider.GetRequiredService<ComplianceModuleFilter>().OnActionExecutionAsync(context,
            async () =>
            {
                reached = true;
                var arguments = action.GetParameters()
                    .Select(p => p.ParameterType == typeof(int) ? 1 : (object?)Activator.CreateInstance(p.ParameterType))
                    .ToArray();
                var returned = action.Invoke(controller, arguments);
                if (returned is Task task)
                {
                    await task;
                }

                return new ActionExecutedContext(actionContext, new List<IFilterMetadata>(), controller);
            });
        return (context.Result, reached);
    }

    /// <summary>An SDK core that counts how often it is asked for; asking means the SDK would be queried.</summary>
    private sealed class SpyCoreService : IEFormCoreService
    {
        public int Calls { get; private set; }

        public Task<eFormCore.Core> GetCore()
        {
            Calls++;
            throw new InvalidOperationException("The SDK must not be reached while the module is off");
        }

        public void LogEvent(string appendText) { }

        public void LogException(string appendText) { }
    }

    /// <summary>
    /// Counts every EF Core command sent to this fixture's SDK database, from any context (EF's global
    /// diagnostic listener; the container's host and port tell this fixture's database from the others').
    /// </summary>
    private sealed class SdkCommandCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>,
        IDisposable
    {
        private readonly string _dataSource;
        private readonly string _port;
        private readonly List<IDisposable> _subscriptions = [];
        private int _count;

        public SdkCommandCounter(string sdkConnectionString)
        {
            var builder = new MySqlConnector.MySqlConnectionStringBuilder(sdkConnectionString);
            _dataSource = builder.Server;
            _port = builder.Port.ToString();
            _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));
        }

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        void IObserver<DiagnosticListener>.OnNext(DiagnosticListener listener)
        {
            if (listener.Name == DbLoggerCategory.Name)
            {
                lock (_subscriptions)
                {
                    _subscriptions.Add(listener.Subscribe(this));
                }
            }
        }

        void IObserver<KeyValuePair<string, object?>>.OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key == RelationalEventId.CommandExecuting.Name &&
                value.Value is CommandEventData { Command.Connection: { } connection } &&
                connection.Database == "420_SDK" &&
                connection.ConnectionString.Contains(_port, StringComparison.Ordinal) &&
                connection.DataSource.Contains(_dataSource, StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _count);
            }
        }

        public void OnCompleted() { }

        public void OnError(Exception error) { }

        public void Dispose()
        {
            lock (_subscriptions)
            {
                foreach (var subscription in _subscriptions)
                {
                    subscription.Dispose();
                }
            }
        }
    }
}
