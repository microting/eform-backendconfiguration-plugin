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

#nullable enable

using System;
using System.IO;
using System.Linq;
using BackendConfiguration.Pn.Grpc.Adhoc;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.GrpcServices;

/// <summary>
/// Shared by the frozen AdhocGrpc contract fixtures (v1 #1566, M6 #1569): the compiled
/// contract, fixture loading, and the "frozen file parses like the compiler" check.
/// </summary>
internal static class AdhocProtoFixtures
{
    /// <summary>The AdhocGrpc contract this server build speaks.</summary>
    public static readonly ProtoContract Current = ProtoContract.FromDescriptor(AdhocReflection.Descriptor);

    public static string Source(string fileName) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", fileName));

    /// <summary>
    /// Guards the hand-written parser against the compiler. With <paramref name="exact"/> the frozen
    /// file and the compiled proto must be the same contract (services, messages and enums, key by
    /// key); otherwise only the frozen-side subset is compared, which is what holds once later
    /// changes have added to adhoc.proto.
    /// </summary>
    public static void AssertParsesLikeCompiler(ProtoContract frozen, bool exact, string relaxHint = "")
    {
        Assert.That(frozen.Package, Is.EqualTo(Current.Package), "package" + relaxHint);

        foreach (var (name, methods) in frozen.Services)
        {
            Assert.That(Current.Services.TryGetValue(name, out var compiled), Is.True, $"service {name} is missing from the compiled contract");
            if (exact)
            {
                Assert.That(methods, Is.EqualTo(compiled), $"service {name}{relaxHint}");
            }
            else
            {
                Assert.That(compiled, Is.SupersetOf(methods), $"service {name}");
            }
        }

        foreach (var (name, fields) in frozen.Messages)
        {
            Assert.That(Current.Messages.TryGetValue(name, out var compiled), Is.True, $"{name} is missing from the compiled contract");
            var expected = exact ? compiled! : compiled!.Where(f => fields.Any(x => x.Number == f.Number)).ToList();
            Assert.That(fields, Is.EqualTo(expected), name + relaxHint);
        }

        foreach (var (name, values) in frozen.Enums)
        {
            Assert.That(Current.Enums.TryGetValue(name, out var compiled), Is.True, $"{name} is missing from the compiled contract");
            var expected = exact ? compiled! : compiled!.Where(v => values.ContainsKey(v.Key));
            Assert.That(values, Is.EquivalentTo(expected), name + relaxHint);
        }

        if (exact)
        {
            Assert.That(frozen.Services.Keys, Is.EquivalentTo(Current.Services.Keys), "services" + relaxHint);
            Assert.That(frozen.Messages.Keys, Is.EquivalentTo(Current.Messages.Keys), "messages" + relaxHint);
            Assert.That(frozen.Enums.Keys, Is.EquivalentTo(Current.Enums.Keys), "enums" + relaxHint);
        }
    }
}
