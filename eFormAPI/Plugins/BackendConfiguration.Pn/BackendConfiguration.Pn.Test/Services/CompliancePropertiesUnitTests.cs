#nullable enable
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Services.ComplianceProperties;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// "Compliance (ny)" › "Ejendomme" (R7) without a database: the CVR prefill is best effort, so every failure is "no
/// owner"; the address line and the PlanningTag name (EJ-4) are pure.
/// </summary>
[TestFixture]
public class CompliancePropertiesUnitTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public Uri? LastUri { get; private set; }
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastUri = request.RequestUri;
            return answer(request);
        }
    }

    private static (CvrLookup Lookup, StubHandler Handler) Lookup(HttpStatusCode status, string body)
    {
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body)
        }));
        return (LookupOver(handler), handler);
    }

    private static CvrLookup LookupOver(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri(CvrLookup.BaseAddress) });

    [Test]
    public async Task CvrLookup_AsksCvrapiOverHttps_AndAnswersTheTrimmedName()
    {
        var (lookup, handler) = Lookup(HttpStatusCode.OK, """{"vat":12345678,"name":" Hedegård ApS "}""");

        Assert.That(await lookup.OwnerNameAsync("12345678"), Is.EqualTo("Hedegård ApS"));
        Assert.That(handler.LastUri, Is.EqualTo(new Uri("https://cvrapi.dk/api?vat=12345678&country=dk")));
    }

    [TestCase("1234567")]
    [TestCase("123456789")]
    [TestCase("1234567a")]
    [TestCase("")]
    public async Task CvrLookup_DoesNotAskForANumberThatIsNotEightDigits(string cvr)
    {
        var (lookup, handler) = Lookup(HttpStatusCode.OK, """{"name":"x"}""");

        Assert.That(await lookup.OwnerNameAsync(cvr), Is.Null);
        Assert.That(handler.Calls, Is.Zero);
    }

    [TestCase(HttpStatusCode.OK, """{"error":"NOT_FOUND"}""")]
    [TestCase(HttpStatusCode.OK, """{"name":"  "}""")]
    [TestCase(HttpStatusCode.OK, """{"name":42}""")]
    [TestCase(HttpStatusCode.OK, """[]""")]
    [TestCase(HttpStatusCode.OK, """not json""")]
    [TestCase(HttpStatusCode.TooManyRequests, """{"name":"Hedegård ApS"}""")]
    [TestCase(HttpStatusCode.InternalServerError, "")]
    public async Task CvrLookup_AnswersNull_ForEveryAnswerWithoutAName(HttpStatusCode status, string body)
    {
        var (lookup, _) = Lookup(status, body);

        Assert.That(await lookup.OwnerNameAsync("12345678"), Is.Null);
    }

    [Test]
    public async Task CvrLookup_AnswersNull_WhenTheServiceIsUnreachableOrSlow()
    {
        var unreachable = LookupOver(new StubHandler(_ => throw new HttpRequestException("dns")));
        var slow = LookupOver(new StubHandler(_ => throw new TaskCanceledException("timeout")));

        Assert.That(await unreachable.OwnerNameAsync("12345678"), Is.Null);
        Assert.That(await slow.OwnerNameAsync("12345678"), Is.Null);
        Assert.That(CvrLookup.Timeout, Is.LessThanOrEqualTo(TimeSpan.FromSeconds(3)), "the dialog never waits long");
    }

    [Test]
    public void Registrations_ResolveTheLookupWithItsBaseAddressAndTimeout()
    {
        var services = new ServiceCollection();
        CompliancePropertiesRegistrations.Add(services);
        using var provider = services.BuildServiceProvider();

        Assert.That(provider.GetRequiredService<ICvrLookup>(), Is.InstanceOf<CvrLookup>());
        var http = provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(ICvrLookup));
        Assert.That(http.BaseAddress, Is.EqualTo(new Uri(CvrLookup.BaseAddress)));
        Assert.That(http.Timeout, Is.EqualTo(CvrLookup.Timeout));
        Assert.That(http.DefaultRequestHeaders.UserAgent.ToString(), Does.StartWith("Microting"));
    }

    [Test]
    public void AddressLine_IsStreetCommaPostcodeTown() =>
        Assert.That(CompliancePropertiesService.AddressLine("Hedevej 12", "6600", "Vejen"),
            Is.EqualTo("Hedevej 12, 6600 Vejen"));

    [Test]
    public void PlanningTagName_DoesNotRepeatTheAddress_WhenItIsTheName()
    {
        Assert.That(CompliancePropertiesService.PlanningTagName("Hedevej 12, 6600 Vejen", "Hedevej 12, 6600 Vejen"),
            Is.EqualTo("0. Hedevej 12, 6600 Vejen"));
        Assert.That(CompliancePropertiesService.PlanningTagName("Hedegård", "Hedevej 12, 6600 Vejen"),
            Is.EqualTo("0. Hedegård - Hedevej 12, 6600 Vejen"), "an own name keeps the old form");
    }

    [TestCase(null, null)]
    [TestCase("", null)]
    [TestCase("  ", null)]
    [TestCase(" 123456 ", "123456")]
    public void Normalise_StoresEmptyNumbersAsNull(string? value, string? expected) =>
        Assert.That(PropertyValidator.Normalise(value), Is.EqualTo(expected));
}
