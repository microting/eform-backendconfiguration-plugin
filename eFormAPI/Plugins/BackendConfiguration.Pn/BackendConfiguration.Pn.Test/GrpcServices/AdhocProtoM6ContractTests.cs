/*
The MIT License (MIT)
Copyright (c) 2007 - 2026 Microting A/S
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:
The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using System;
using System.IO;
using System.Linq;
using BackendConfiguration.Pn.Grpc.Adhoc;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.GrpcServices;

/// <summary>
/// flutter-adhoc's M6 data layer is generated from TestData/adhoc.m6.frozen.proto (spec §17.2).
/// The server slices that fill in the M6 rpcs (WS-G, WS-J, WS-K) may add to adhoc.proto, but
/// they must not rename, renumber or retype anything in that file, nor add or drop proto3
/// <c>optional</c>. This fixture fails when they do. Never edit the frozen file; a later
/// contract gets its own fixture (#1569).
/// </summary>
[TestFixture]
public class AdhocProtoM6ContractTests
{
    private static readonly string M6Source =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "adhoc.m6.frozen.proto"));

    private static readonly ProtoContract M6 = ProtoContract.Parse(M6Source);

    private static readonly ProtoContract Current = ProtoContract.FromDescriptor(AdhocReflection.Descriptor);

    [Test]
    public void CompiledContract_KeepsTheM6Contract()
    {
        var breaks = ProtoContractDiff.FindBreakingChanges(M6, Current);

        Assert.That(breaks, Is.Empty, ProtoContractDiff.Describe(breaks));
    }

    /// <summary>
    /// While the compiled proto and the M6 file are the same contract, the parse must equal the
    /// descriptor exactly (catches a typo in the frozen copy). Later additive slices relax this to
    /// the M6-side subset, as AdhocProtoCompatibilityTests.FrozenFixture_ParsesLikeTheCompiler does.
    /// </summary>
    [Test]
    public void M6Fixture_ParsesLikeTheCompiler()
    {
        Assert.That(M6.Package, Is.EqualTo(Current.Package));

        Assert.That(M6.Services.Keys, Is.EquivalentTo(Current.Services.Keys));
        foreach (var (name, methods) in M6.Services)
        {
            Assert.That(methods, Is.EqualTo(Current.Services[name]), $"service {name}");
        }

        Assert.That(M6.Messages.Keys, Is.EquivalentTo(Current.Messages.Keys));
        foreach (var (name, fields) in M6.Messages)
        {
            Assert.That(fields, Is.EqualTo(Current.Messages[name]), name);
        }

        Assert.That(M6.Enums.Keys, Is.EquivalentTo(Current.Enums.Keys));
        foreach (var (name, values) in M6.Enums)
        {
            Assert.That(values, Is.EquivalentTo(Current.Enums[name]), name);
        }
    }

    [Test]
    public void M6Fixture_PinsTheNewNumbers()
    {
        Assert.That(M6.Services["AdhocGrpc"].Select(m => m.Name),
            Is.SupersetOf(new[] { "Reassign", "MarkSeen", "RemovePhoto", "GetCreatePolicy", "ListGroups" }));
        Assert.That(M6.Services["AdhocGrpc"], Has.Count.EqualTo(24));
        Assert.That(M6.Messages, Has.Count.EqualTo(52));
        Assert.That(M6.Messages["backend_configuration.AdhocTask"].Select(f => f.Number), Is.EqualTo(Enumerable.Range(1, 37)));
        Assert.That(M6.Messages["backend_configuration.CreateTaskRequest"].Select(f => f.Number), Is.EqualTo(Enumerable.Range(1, 20)));
        Assert.That(M6.Messages["backend_configuration.UpdateTaskRequest"].Select(f => f.Number), Is.EqualTo(Enumerable.Range(1, 22)));
        Assert.That(M6.Messages["backend_configuration.CurrentWorker"].Select(f => f.Number), Is.EqualTo(Enumerable.Range(1, 8)));
        Assert.That(M6.Messages["backend_configuration.ListTasksResponse"].Select(f => f.Number), Is.EqualTo(Enumerable.Range(1, 5)));
        Assert.That(M6.Enums["backend_configuration.AdhocStatus"].Values, Is.EquivalentTo(Enumerable.Range(0, 6)));
        Assert.That(M6.Enums["backend_configuration.AdhocEventType"].Values, Is.EquivalentTo(Enumerable.Range(0, 18)));
        Assert.That(M6.Messages.ContainsKey("backend_configuration.RemoveTaskPhotoRequest"), Is.True);

        // The three proto3 `optional` fields: C# gets Has…/Clear… so "unset" differs from 0 (midnight).
        var optional = M6.Messages
            .SelectMany(m => m.Value.Where(f => f.Optional).Select(f => $"{m.Key}.{f.Name}"))
            .ToList();
        Assert.That(optional, Is.EquivalentTo(new[]
        {
            "backend_configuration.CreateTaskRequest.deadline_time_minutes",
            "backend_configuration.UpdateTaskRequest.deadline_time_minutes",
            "backend_configuration.AdhocTask.deadline_time_minutes",
        }));
    }
}
