#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.GrpcServices;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The shared app-server contract scenes (WS-R, <c>TestData/AdhocContract/*.json</c>) run against the real
/// <see cref="AdhocGrpcService"/> and database, as one app caller. flutter-adhoc runs the same files against its fake
/// server, so a server change that breaks the app goes red here, where it is made.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocContractSceneTests : TestBaseSetup
{
    private static readonly JsonFormatter Formatter =
        new(JsonFormatter.Settings.Default.WithFormatDefaultValues(true));

    private readonly List<BackendConfigurationPnDbContext> _freshContexts = [];
    private IEFormCoreService _core = null!;

    [SetUp]
    public async Task SetUpCore() => _core = AdhocTestKit.CoreHelperFor(await GetCore());

    [TearDown]
    public async Task DisposeFreshContexts()
    {
        foreach (var db in _freshContexts)
        {
            await db.DisposeAsync();
        }

        _freshContexts.Clear();
    }

    public static IEnumerable<TestCaseData> Scenes() =>
        ContractScene.Files().Select(f => new TestCaseData(Path.GetFileName(f)).SetName($"Scene: {Path.GetFileName(f)}"));

    [TestCaseSource(nameof(Scenes))]
    public Task Scene(string file) => RunAsync(ContractScene.Load(Path.Combine(ContractScene.Directory, file)));

    [Test]
    public async Task Scene_UnknownRpc_Fails()
    {
        var scene = ContractScene.Parse("inline.json", """{"steps":[{"rpc":"Nope","request":{}}]}""");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(scene));
        Assert.That(ex!.Message, Does.Contain("Nope"));
    }

    [Test]
    public async Task Scene_UnknownRequestField_Fails()
    {
        var scene = ContractScene.Parse("inline.json", """{"steps":[{"rpc":"GetTask","request":{"taskID":"1"}}]}""");

        await Assert.ThrowsAsync<InvalidProtocolBufferException>(() => RunAsync(scene));
    }

    [Test]
    public async Task Scene_UnknownCaptureName_Fails()
    {
        var scene = ContractScene.Parse("inline.json",
            """{"steps":[{"rpc":"GetTask","request":{"taskId":"${tsakId}"},"expectError":{"code":"NOT_FOUND"}}]}""");

        await Assert.ThrowsAsync<KeyNotFoundException>(() => RunAsync(scene));
    }

    [Test]
    public void Scene_NullClientVersion_SendsNoHeader()
    {
        var scene = ContractScene.Parse("inline.json",
            """{"steps":[{"rpc":"ListTasks","clientVersion":null},{"rpc":"ListTasks"}]}""");
        string? Sent(ContractStep step) =>
            ContextFor(scene, step).RequestHeaders.GetValue(AdhocActorResolver.ClientVersionHeader);

        Assert.That(Sent(scene.Steps[0]), Is.Null);
        Assert.That(Sent(scene.Steps[1]), Is.EqualTo(ContractScene.DefaultClientVersion));
    }

    private static AdhocCallContext ContextFor(ContractScene scene, ContractStep step) =>
        new(scene.ClientVersionFor(step));

    private async Task RunAsync(ContractScene scene)
    {
        var vars = await GivenAsync(scene);
        for (var i = 0; i < scene.Steps.Count; i++)
        {
            var step = scene.Steps[i];
            var where = $"{scene.Name} step {i} ({step.Rpc})";
            var (method, descriptor) = Rpc(step.Rpc);
            var me = int.Parse(vars["me"], CultureInfo.InvariantCulture);
            object service = method.DeclaringType == typeof(SettingsGrpcService) ? SettingsAs(me) : As(me);
            var request = JsonParser.Default.Parse(ContractMatcher.Interpolate(step.Request, vars).ToJsonString(),
                descriptor);

            JsonNode? response = null;
            RpcException? error = null;
            try
            {
                var task = (Task)method.Invoke(service, [request, ContextFor(scene, step)])!;
                await task;
                var result = (IMessage)task.GetType().GetProperty(nameof(Task<object>.Result))!.GetValue(task)!;
                response = JsonNode.Parse(Formatter.Format(result));
            }
            catch (RpcException ex)
            {
                error = ex;
            }

            if (step.ExpectError != null)
            {
                AssertError(where, step.ExpectError, error, response);
                continue;
            }

            if (error != null)
            {
                Assert.Fail($"{where}: failed with {UpperSnake(error.StatusCode)} \"{error.Status.Detail}\".");
            }

            if (step.Expect != null)
            {
                var expect = ContractMatcher.Interpolate(step.Expect, vars).AsObject();
                var mismatches = ContractMatcher.Mismatches(response, expect);
                Assert.That(mismatches, Is.Empty,
                    $"{where}: {string.Join("; ", mismatches)}\nactual: {response?.ToJsonString()}");
            }

            foreach (var (name, path) in step.Capture)
            {
                vars[name] = ContractMatcher.Capture(response, path);
            }
        }
    }

    private static void AssertError(string where, JsonObject expectError, RpcException? error, JsonNode? response)
    {
        Assert.That(error, Is.Not.Null, $"{where}: expected an error, got {response?.ToJsonString()}");
        Assert.That(UpperSnake(error!.StatusCode), Is.EqualTo(expectError["code"]!.GetValue<string>()),
            $"{where}: status code (detail \"{error.Status.Detail}\")");
        if (expectError["message"] is { } message)
        {
            Assert.That(error.Status.Detail, Is.EqualTo(message.GetValue<string>()), $"{where}: status detail");
        }
    }

    /// <summary>A fresh caller on a property it can see; applies <c>given</c>. Returns the harness variables.</summary>
    private async Task<Dictionary<string, string>> GivenAsync(ContractScene scene)
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await db.UserNotificationPreferences.ExecuteDeleteAsync();
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.MinClientVersionName, null);
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.ClientCutoffUtcName, null);

        var me = AdhocTestKit.NextSiteId();
        var property = await AdhocTestKit.PropertyWithAsync(db, me);

        if (scene.Given["submitOnly"]?.GetValue<bool>() == true)
        {
            await AdhocTestKit.EnableSubmitOnlyAsync(db);
        }

        if (scene.Given["clientCutoff"] is JsonObject cutoff)
        {
            await AdhocTestKit.SetSettingAsync(db, AdhocSettings.MinClientVersionName,
                cutoff["minClientVersion"]!.GetValue<string>());
            // Passed = a cutoff long gone; not passed = one far ahead.
            await AdhocTestKit.SetSettingAsync(db, AdhocSettings.ClientCutoffUtcName,
                cutoff["passed"]?.GetValue<bool>() == true ? "2000-01-01T00:00:00Z" : "2999-01-01T00:00:00Z");
        }

        return new Dictionary<string, string>
        {
            ["me"] = me.ToString(CultureInfo.InvariantCulture),
            ["property"] = property.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// The public unary method <paramref name="rpc"/> and its request descriptor, looked up on AdhocGrpc and then on
    /// Settings (phase 4: GetUserPrefs/SetUserPrefs). RPC names are unique across the two services.
    /// </summary>
    private static (MethodInfo Method, MessageDescriptor Request) Rpc(string rpc)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var method = typeof(AdhocGrpcService).GetMethod(rpc, flags)
                     ?? typeof(SettingsGrpcService).GetMethod(rpc, flags);
        var parameters = method?.GetParameters();
        if (parameters is not { Length: 2 } || parameters[1].ParameterType != typeof(ServerCallContext)
            || !typeof(IMessage).IsAssignableFrom(parameters[0].ParameterType))
        {
            throw new InvalidOperationException($"unknown or non-unary rpc \"{rpc}\"");
        }

        var descriptor = (MessageDescriptor)parameters[0].ParameterType
            .GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        return (method!, descriptor);
    }

    /// <summary>The app signed in as <paramref name="site"/>, on its own context as a separate request has.</summary>
    private AdhocGrpcService As(int site)
    {
        var db = CreateFreshBackendConfigurationDbContext();
        _freshContexts.Add(db);
        return AdhocTestKit.GrpcAs(db, BaseDbContext, site, _core);
    }

    /// <summary>The Settings service as the app signed in as <paramref name="site"/>, on its own context.</summary>
    private SettingsGrpcService SettingsAs(int site)
    {
        var db = CreateFreshBackendConfigurationDbContext();
        _freshContexts.Add(db);
        return AdhocTestKit.SettingsAs(db, site);
    }

    /// <summary><c>FailedPrecondition</c> → <c>FAILED_PRECONDITION</c>, the gRPC status name.</summary>
    private static string UpperSnake(StatusCode code)
    {
        var name = code.ToString();
        var sb = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
            {
                sb.Append('_');
            }

            sb.Append(char.ToUpperInvariant(name[i]));
        }

        return sb.ToString();
    }
}
