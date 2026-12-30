// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The binding cross-repo GS1 grammar (controller ruling 2026-10-04): the app, this backend
/// and chemicalbase must give the same answer for every vector in TestData/gs1-vectors.json,
/// which is a verbatim copy of the shared file. gtin null = reject.
/// </summary>
[TestFixture]
public class Gs1VectorTests
{
    private static IEnumerable<TestCaseData> Vectors()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "gs1-vectors.json")));
        var index = 0;
        foreach (var vector in json.RootElement.GetProperty("vectors").EnumerateArray())
        {
            var input = vector.TryGetProperty("repeat", out var repeat)
                ? string.Concat(Enumerable.Repeat(repeat.GetProperty("text").GetString(), repeat.GetProperty("count").GetInt32()))
                : vector.GetProperty("input").GetString();
            var gtin = vector.GetProperty("gtin").ValueKind == JsonValueKind.Null ? null : vector.GetProperty("gtin").GetString();
            yield return new TestCaseData(input, gtin).SetName($"TryExtractGtin_MatchesTheSharedVector_{index++:00}");
        }
    }

    [Test]
    public void TheVectorFileIsPresentAndComplete()
    {
        Assert.That(Vectors().Count(), Is.EqualTo(26));
    }

    [TestCaseSource(nameof(Vectors))]
    public void TryExtractGtin_MatchesTheSharedVector(string input, string expected)
    {
        var accepted = false;
        string gtin = null;
        Assert.That(() => accepted = Gs1.TryExtractGtin(input, out gtin), Throws.Nothing);
        Assert.That(accepted, Is.EqualTo(expected != null), input);
        Assert.That(gtin, Is.EqualTo(expected));
    }
}
