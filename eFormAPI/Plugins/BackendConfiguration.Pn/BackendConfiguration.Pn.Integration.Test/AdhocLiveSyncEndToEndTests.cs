#nullable enable
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Hubs;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.PushNotificationService;
using eFormCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Localization.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data;
using NSubstitute;
using RawHubClient = BackendConfiguration.Pn.Integration.Test.LiveHubWireTests.RawHubClient;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Adhoc live sync, phase 1, end to end through the plugin's own DI: a real Kestrel host whose services are the
/// plugin's <see cref="EformBackendConfigurationPlugin.ConfigureServices"/> (so the decorators, the scoped signal, the
/// gate and the hub sink are wired exactly as in production), the real JwtBearer handler and the plugin's hub mapping
/// (as <see cref="LiveHubWireTests"/>), and two raw SignalR connections: web user U on <c>adhoc-property-{p}</c> and
/// worker A on <c>adhoc-site-{A}</c>. A web <c>PUT adhoc/{id}</c> runs through the real <see cref="AdhocController"/>
/// built from the same container. Faked at their seams, as in the wire test: the host's user service and localizer,
/// the SDK site of a login and a login's live sites. The plugin's background services are not started (this test exercises none of
/// them), and its <c>Configure</c> (migrations, startup repairs) is not run: only its hub mapping.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocLiveSyncEndToEndTests : TestBaseSetup
{
    private const string Issuer = "adhoc-live-sync-e2e";
    private const string SigningKey = "an-adhoc-live-sync-e2e-signing-key-that-is-long-enough-for-hs256-0123";
    private const int WebUserId = 8201;
    private const int WorkerUserId = 8202;

    /// <summary>
    /// How long a connection is watched for a second (or any) message. The hub send is started by the request and runs
    /// on the thread pool right after it (the write does not wait for it), so a duplicate would follow the first within
    /// milliseconds, and the first itself is awaited with a bound (<c>NextRecordAsync</c>).
    /// </summary>
    private static readonly TimeSpan QuietWindow = TimeSpan.FromSeconds(2);

    private WebApplication _app = null!;
    private Core _core = null!;
    private int _port;
    private int _siteA;
    private int _property;
    private int _taskId;
    private IAdhocPushNotificationService _push = null!;

    [SetUp]
    public async Task StartHost()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, true);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LiveSyncEnabledName, null);
        _siteA = AdhocTestKit.NextSiteId();
        _property = await AdhocTestKit.PropertyWithAsync(db, _siteA);
        // Seeded before any connection exists: no hint can leave this write.
        _taskId = (await AdhocTestKit.CreateSut(db).CreateTask(AdhocTestKit.Owner(), new AdhocTaskCreateModel
        {
            Title = "Skift filter", PropertyId = _property, AssignedWorkerIds = [_siteA],
        })).Id;
        db.ChangeTracker.Clear();

        _core = await GetCore();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        // The host's AddEFormAuth, minus cookies and policies (LiveHubWireTests).
        builder.Services.AddAuthentication(o => o.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(cfg =>
            {
                cfg.RequireHttpsMetadata = false;
                cfg.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = Issuer,
                    ValidAudience = Issuer,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey))
                };
            });

        // What the host and the plugin's ConfigureDbContext register: the databases and the SDK core
        // (ConfigureServices seeds the plugin's eForms through it).
        AddContext<BackendConfigurationPnDbContext>(builder.Services, "420_eform-backend-configuration-plugin");
        AddContext<ItemsPlanningPnDbContext>(builder.Services, "420_eform-angular-items-planning-plugin");
        AddContext<TimePlanningPnDbContext>(builder.Services, "420_eform-angular-time-planning-plugin");
        AddContext<BaseDbContext>(builder.Services, "420_Angular");
        builder.Services.AddSingleton(AdhocTestKit.CoreHelperFor(_core));
        builder.Services.AddSingleton(Users());
        builder.Services.AddSingleton(LoginSites());
        // The host's localizer, behind the plugin's localization service (the controller's error texts only).
        builder.Services.AddSingleton(Substitute.For<IEformLocalizerFactory>());

        var hostedBefore = HostedServices(builder.Services);
        new EformBackendConfigurationPlugin().ConfigureServices(builder.Services);
        foreach (var hosted in HostedServices(builder.Services).Except(hostedBefore).ToList())
            builder.Services.Remove(hosted);

        // The push sender, replaced in the container so the silent sink's own scope resolves the recording fake.
        _push = Substitute.For<IAdhocPushNotificationService>();
        foreach (var d in builder.Services.Where(d => d.ServiceType == typeof(IAdhocPushNotificationService)).ToList())
            builder.Services.Remove(d);
        builder.Services.AddSingleton(_push);

        // The SDK site of a login, faked after the plugin's own registration so it wins.
        var sites = Substitute.For<IGrpcSiteResolver>();
        sites.GetSdkSiteIdForUserAsync(Arg.Any<EformUser>()).Returns(Task.FromResult(0));
        sites.GetSdkSiteIdForUserAsync(Arg.Is<EformUser>(u => u.Id == WorkerUserId)).Returns(Task.FromResult(_siteA));
        builder.Services.AddSingleton(sites);

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseRouting();
        _app.MapBackendConfigurationLiveHub();
        await _app.StartAsync();
        _port = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .Single()).Port;
    }

    [TearDown]
    public async Task StopHost()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private void AddContext<TContext>(IServiceCollection services, string database) where TContext : DbContext
    {
        var connection = ConnectionStringFor(database);
        services.AddDbContext<TContext>(o => o.UseMySql(connection, ServerVersion.AutoDetect(connection)));
    }

    private static List<ServiceDescriptor> HostedServices(IServiceCollection services) =>
        services.Where(d => d.ServiceType == typeof(IHostedService)).ToList();

    /// <summary>
    /// The host's user service: the request's login is web user U, a tenant admin with no SDK site (so the real
    /// <see cref="AdhocActorResolver"/> makes it the Owner); the hub looks both logins up by id.
    /// </summary>
    private static IUserService Users()
    {
        var web = new EformUser { Id = WebUserId, Email = "adhoc-e2e-web@example.test", IsActive = true };
        var worker = new EformUser { Id = WorkerUserId, Email = "adhoc-e2e-worker@example.test", IsActive = true };
        var users = Substitute.For<IUserService>();
        users.UserId.Returns(WebUserId);
        users.IsAdmin().Returns(true);
        users.GetCurrentUserAsync().Returns(Task.FromResult(web));
        users.GetCurrentUserFullName().Returns(Task.FromResult("Jane Doe"));
        users.GetByIdAsync(WebUserId).Returns(Task.FromResult(web));
        users.GetByIdAsync(WorkerUserId).Returns(Task.FromResult(worker));
        return users;
    }

    private ILiveCallerSites LoginSites()
    {
        var sites = Substitute.For<ILiveCallerSites>();
        sites.GetLiveSiteIdsAsync(Arg.Any<int>()).Returns(Task.FromResult<IReadOnlyList<int>>([]));
        sites.GetLiveSiteIdsAsync(WorkerUserId).Returns(_ => Task.FromResult<IReadOnlyList<int>>([_siteA]));
        return sites;
    }

    /// <summary>A token as the host's AuthService.GenerateToken mints it, plus the claims the login holds.</summary>
    private static string Token(int userId, params Claim[] extra)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(AuthConsts.ClaimLastUpdateKey,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        claims.AddRange(extra);
        var credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)),
            SecurityAlgorithms.HmacSha256);
        var expires = DateTime.UtcNow.AddHours(1);
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(Issuer, Issuer, claims,
            notBefore: expires.AddHours(-24), expires: expires, signingCredentials: credentials));
    }

    private async Task<RawHubClient> ConnectAsync(string token)
    {
        var client = await RawHubClient.ConnectAsync(new Uri(
            $"ws://127.0.0.1:{_port}{LiveHubContract.HubPath}?{"access" + "_token"}={Uri.EscapeDataString(token)}"));
        Assert.That(await client.HandshakeAsync(), Is.EqualTo("{}"));
        return client;
    }

    /// <summary>Web user U (tenant admin with the plugin permission) on the property's adhoc group.</summary>
    private async Task<RawHubClient> WebPageAsync()
    {
        var client = await ConnectAsync(Token(WebUserId,
            new Claim(BackendConfigurationClaims.AccessBackendConfigurationPlugin, AuthConsts.ClaimDefaultValue),
            new Claim(ClaimTypes.Role, EformRole.Admin)));
        Assert.That(await client.InvokeAsync("1", "JoinAdhocProperty", $"{_property}"),
            Is.EqualTo("""{"type":3,"invocationId":"1","result":{"v":1,"code":"ok"}}"""));
        return client;
    }

    /// <summary>Worker A's app on its adhoc site group.</summary>
    private async Task<RawHubClient> WorkerAppAsync()
    {
        var client = await ConnectAsync(Token(WorkerUserId, new Claim(ClaimTypes.Role, "user")));
        Assert.That(await client.InvokeAsync("1", "JoinAdhocSite"),
            Is.EqualTo("""{"type":3,"invocationId":"1","result":{"v":1,"code":"ok"}}"""));
        return client;
    }

    private Task SetLiveSyncAsync(bool on) =>
        AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.LiveSyncEnabledName,
            on ? "true" : "false");

    /// <summary>
    /// The web edit as the REST endpoint runs it: the real controller, resolved in its own request scope, sending the
    /// edit version the page read.
    /// </summary>
    private async Task UpdateOnTheWebAsync(string title)
    {
        var editVersion = await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking()
            .Where(t => t.Id == _taskId).Select(t => t.EditVersion).SingleAsync();
        using var scope = _app.Services.CreateScope();
        var controller = ActivatorUtilities.CreateInstance<AdhocController>(scope.ServiceProvider);
        var result = await controller.UpdateTask(_taskId, new AdhocTaskCreateModel
        {
            Title = title, PropertyId = _property, AssignedWorkerIds = [_siteA], ExpectedEditVersion = editVersion,
        });
        Assert.That(result.Success, Is.True, result.Message);
    }

    private string ChangedFrame(params int[] taskIds) =>
        $$$"""{"type":1,"target":"AdhocChanged","arguments":[{"v":1,"property_id":"{{{_property}}}","task_ids":[{{{string.Join(",", taskIds.Select(id => $"\"{id}\""))}}}],"kind":"changed"}]}""";

    /// <summary>Each connection gets exactly <paramref name="expected"/> and nothing more within the quiet window.</summary>
    private static async Task ExpectExactlyOnceAsync(string expected, params RawHubClient[] clients)
    {
        var received = await Task.WhenAll(clients.Select(async client =>
        {
            var first = await client.NextRecordAsync();
            return (First: first, Then: await client.RecordsWithinAsync(QuietWindow));
        }));
        Assert.Multiple(() =>
        {
            for (var i = 0; i < received.Length; i++)
            {
                Assert.That(received[i].First, Is.EqualTo(expected), $"connection {i}: the hint");
                Assert.That(received[i].Then, Is.Empty, $"connection {i}: nothing after it");
            }
        });
    }

    private static async Task ExpectNothingAsync(params RawHubClient[] clients)
    {
        var received = await Task.WhenAll(clients.Select(client => client.RecordsWithinAsync(QuietWindow)));
        Assert.Multiple(() =>
        {
            for (var i = 0; i < received.Length; i++)
                Assert.That(received[i], Is.Empty, $"connection {i}");
        });
    }

    // ------------------------------------------------------------------

    [Test]
    public void The_plugin_registers_the_signalling_decorators_and_hands_the_admin_service_the_signal()
    {
        using var scope = _app.Services.CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<IAdhocAdminService>();
        var injected = typeof(AdhocAdminService)
            .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(f => f.FieldType == typeof(IAdhocChangeSignal))
            .GetValue(admin);

        Assert.Multiple(() =>
        {
            Assert.That(scope.ServiceProvider.GetRequiredService<IBackendConfigurationAdhocService>(),
                Is.InstanceOf<SignallingAdhocService>());
            Assert.That(scope.ServiceProvider.GetRequiredService<IAdhocFolderService>(),
                Is.InstanceOf<SignallingAdhocFolderService>());
            Assert.That(admin, Is.InstanceOf<AdhocAdminService>());
            Assert.That(injected, Is.SameAs(scope.ServiceProvider.GetRequiredService<IAdhocChangeSignal>()),
                "the request's own signal, not the null default");
        });
    }

    [Test]
    public async Task A_web_edit_reaches_the_web_page_and_the_assignees_app_exactly_once()
    {
        await SetLiveSyncAsync(true);
        await using var web = await WebPageAsync();
        await using var worker = await WorkerAppAsync();

        await UpdateOnTheWebAsync("Skift filter og pakning");

        await ExpectExactlyOnceAsync(ChangedFrame(_taskId), web, worker);
    }

    [Test]
    public async Task With_the_gate_off_neither_connection_hears_anything_until_it_is_switched_on()
    {
        await SetLiveSyncAsync(false);
        await using var web = await WebPageAsync();
        await using var worker = await WorkerAppAsync();

        await UpdateOnTheWebAsync("Skift filter og pakning");

        await ExpectNothingAsync(web, worker);

        // The same connections are live: switched on (and the gate's 60 s cache dropped), the next edit arrives.
        await SetLiveSyncAsync(true);
        _app.Services.GetRequiredService<IMemoryCache>().Remove(AdhocLiveSyncGate.CacheKey);
        await UpdateOnTheWebAsync("Skift filter igen");

        await ExpectExactlyOnceAsync(ChangedFrame(_taskId), web, worker);
    }

    [Test]
    public async Task The_admin_status_resync_from_the_plugin_DI_signals_both_connections()
    {
        // A row as an old build left it: completed, Status still New (AdhocAdminServiceTests).
        await BackendConfigurationPnDbContext!.AdhocTasks.Where(t => t.Id == _taskId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Completed, true).SetProperty(t => t.Status, AdhocTaskStatus.New));
        await SetLiveSyncAsync(true);
        await using var web = await WebPageAsync();
        await using var worker = await WorkerAppAsync();

        using (var scope = _app.Services.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IAdhocAdminService>().ResyncStatusAsync(false);
            Assert.That(result.TasksToDone, Is.EqualTo(1));
        }

        await ExpectExactlyOnceAsync(ChangedFrame(_taskId), web, worker);
    }

    private async Task WhenSilentPushIdleAsync()
    {
        foreach (var sink in _app.Services.GetServices<IAdhocChangeSink>().OfType<AdhocSilentPushSink>())
            await sink.WhenIdleAsync();
    }

    private IEnumerable<IReadOnlyDictionary<string, string>> SilentPushesTo(int siteId) =>
        _push.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IAdhocPushNotificationService.SendSilentToSiteAsync)
                        && (int)c.GetArguments()[0]! == siteId)
            .Select(c => (IReadOnlyDictionary<string, string>)c.GetArguments()[1]!);

    private void AssertTheSilentPush()
    {
        var pushes = SilentPushesTo(_siteA).ToList();
        Assert.That(pushes, Has.Count.EqualTo(1));
        Assert.That(pushes[0], Is.EquivalentTo(new Dictionary<string, string>
        {
            ["type"] = "adhoc_changed",
            ["task_ids"] = _taskId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["property_id"] = _property.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }));
    }

    [Test]
    public async Task A_web_edit_wakes_the_assignees_phone_with_a_silent_push()
    {
        await SetLiveSyncAsync(true);

        await UpdateOnTheWebAsync("Skift filter og pakning");
        await WhenSilentPushIdleAsync();

        AssertTheSilentPush();
    }

    [Test]
    public async Task With_the_gate_off_no_silent_push_is_sent()
    {
        await SetLiveSyncAsync(false);

        await UpdateOnTheWebAsync("Skift filter og pakning");
        await WhenSilentPushIdleAsync();

        Assert.That(_push.ReceivedCalls().Where(c =>
            c.GetMethodInfo().Name == nameof(IAdhocPushNotificationService.SendSilentToSiteAsync)), Is.Empty);
    }

    [Test]
    public async Task Dispatch_push_off_does_not_stop_the_silent_push()
    {
        await AdhocTestKit.SetDispatchPushAsync(BackendConfigurationPnDbContext!, false);
        await SetLiveSyncAsync(true);

        await UpdateOnTheWebAsync("Skift filter og pakning");
        await WhenSilentPushIdleAsync();

        AssertTheSilentPush();
    }
}
