#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceProperties;

using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

/// <summary>The company name of a CVR number, best effort: null on any failure. Only the new Ejendomme dialog asks.</summary>
public interface ICvrLookup
{
    Task<string?> OwnerNameAsync(string cvr, CancellationToken ct = default);
}

/// <summary>
/// cvrapi.dk over https with a short timeout (set on the typed client, <see cref="ComplianceProperties.CompliancePropertiesRegistrations"/>).
/// A non-2xx answer, a timeout, an <c>error</c> field or a body that does not parse all mean "no prefill". The old
/// <c>CvrHelper</c> and its endpoint are not touched.
/// </summary>
public sealed partial class CvrLookup(HttpClient http) : ICvrLookup
{
    public const string BaseAddress = "https://cvrapi.dk/";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    [GeneratedRegex("^[0-9]{8}$")]
    private static partial Regex CvrNumber();

    public async Task<string?> OwnerNameAsync(string cvr, CancellationToken ct = default)
    {
        if (!CvrNumber().IsMatch(cvr))
        {
            return null;
        }

        try
        {
            using var response = await http.GetAsync($"api?vat={cvr}&country=dk", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _)
                || !root.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var text = name.GetString()?.Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            // A lookup that does not answer is no prefill; the user can always type the owner.
            return null;
        }
    }
}
