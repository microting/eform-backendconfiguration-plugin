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
/// Shipped flutter-adhoc builds were compiled from TestData/adhoc.v1.frozen.proto and stay
/// installed for months. This fixture fails when the server's compiled AdhocGrpc contract
/// drops or changes anything in that file (rpcs, messages, fields, field numbers and types,
/// enum values). Adding rpcs, messages, fields or enum values passes.
/// A failure here means an old app would break: make the change additive instead, never
/// edit the frozen file (#1566).
/// </summary>
[TestFixture]
public class AdhocProtoCompatibilityTests
{
    private static readonly string FrozenSource =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "adhoc.v1.frozen.proto"));

    private static readonly ProtoContract Frozen = ProtoContract.Parse(FrozenSource);

    private static readonly ProtoContract Current = ProtoContract.FromDescriptor(AdhocReflection.Descriptor);

    [Test]
    public void CompiledContract_KeepsEverythingTheShippedAppWasBuiltFrom()
    {
        var breaks = ProtoContractDiff.FindBreakingChanges(Frozen, Current);

        Assert.That(breaks, Is.Empty, ProtoContractDiff.Describe(breaks));
    }

    /// <summary>Guards the parser: a frozen file that parsed to nothing would pass trivially.</summary>
    [Test]
    public void FrozenFixture_ParsesToTheWholeV1Contract()
    {
        Assert.That(Frozen.Package, Is.EqualTo("backend_configuration"));
        Assert.That(Frozen.Services.Keys, Is.EqualTo(new[] { "AdhocGrpc" }));
        Assert.That(Frozen.Services["AdhocGrpc"], Has.Count.EqualTo(19));
        Assert.That(Frozen.Enums.Keys, Is.EquivalentTo(new[]
        {
            "backend_configuration.TaskScope", "backend_configuration.ExecutionRule", "backend_configuration.ReminderRepeat",
        }));
        Assert.That(Frozen.Messages, Has.Count.EqualTo(42));
        Assert.That(Frozen.Messages["backend_configuration.AdhocTask"].Select(f => f.Number), Is.EqualTo(Enumerable.Range(1, 26)));
    }

    /// <summary>
    /// Today the frozen file and the compiled descriptor are the same contract, so the parser
    /// must reproduce the descriptor exactly (types, labels, oneofs). Once fields are added
    /// this stops holding by design; only the frozen-side subset is compared.
    /// </summary>
    [Test]
    public void FrozenFixture_ParsesLikeTheCompiler()
    {
        foreach (var (name, fields) in Frozen.Messages)
        {
            Assert.That(Current.Messages.TryGetValue(name, out var compiled), Is.True, $"{name} is missing from the compiled contract");
            Assert.That(fields, Is.EqualTo(compiled!.Where(f => fields.Any(x => x.Number == f.Number))), name);
        }
        Assert.That(Current.Services.TryGetValue("AdhocGrpc", out var methods), Is.True, "AdhocGrpc is missing from the compiled contract");
        foreach (var method in Frozen.Services["AdhocGrpc"])
        {
            Assert.That(methods, Does.Contain(method));
        }
    }

    // --- the diff itself: each row edits a contract the way a server change would ---

    [TestCase("rpc Archive(ArchiveRequest) returns (TaskResponse);", "",
        "rpc AdhocGrpc.Archive: removed or renamed")]
    [TestCase("rpc Archive(ArchiveRequest)", "rpc ArchiveTask(ArchiveRequest)",
        "rpc AdhocGrpc.Archive: removed or renamed")]
    [TestCase("rpc GetPhoto(GetPhotoRequest) returns (stream PhotoChunk);", "rpc GetPhoto(GetPhotoRequest) returns (PhotoChunk);",
        "rpc AdhocGrpc.GetPhoto: server streaming True -> False")]
    [TestCase("rpc Delete(DeleteRequest) returns (DeleteResponse);", "rpc Delete(DeleteRequest) returns (TaskResponse);",
        "rpc AdhocGrpc.Delete: response type backend_configuration.DeleteResponse -> backend_configuration.TaskResponse")]
    [TestCase("rpc Archive(ArchiveRequest)", "rpc Archive(ReopenRequest)",
        "rpc AdhocGrpc.Archive: request type backend_configuration.ArchiveRequest -> backend_configuration.ReopenRequest")]
    [TestCase("rpc UploadPhoto(stream UploadPhotoChunk)", "rpc UploadPhoto(UploadPhotoChunk)",
        "rpc AdhocGrpc.UploadPhoto: client streaming True -> False")]
    [TestCase("  string completed_by = 22;", "  optional string completed_by = 22;",
        "message backend_configuration.AdhocTask field 22 'completed_by': presence implicit -> explicit")]
    [TestCase("message ArchiveRequest {", "message ArchiveTaskRequest {",
        "message backend_configuration.ArchiveRequest: removed or renamed")]
    [TestCase("  string completed_by = 22; // \"\" = null\n", "",
        "message backend_configuration.AdhocTask field 22 'completed_by': removed")]
    [TestCase("  string completed_by = 22;", "  string completed_by = 27;",
        "message backend_configuration.AdhocTask field 22 'completed_by': renumbered to 27")]
    [TestCase("  string completed_by = 22;", "  string completed_by_id = 22;",
        "message backend_configuration.AdhocTask field 22 'completed_by': renamed to 'completed_by_id'")]
    [TestCase("  int32 visible_reminder_minutes = 16;", "  int64 visible_reminder_minutes = 16;",
        "message backend_configuration.AdhocTask field 16 'visible_reminder_minutes': type int32 -> int64")]
    [TestCase("  string task_id = 1;\n  bool completed = 2;", "  int32 task_id = 1;\n  bool completed = 2;",
        "message backend_configuration.SetCompletedRequest field 1 'task_id': type string -> int32")]
    [TestCase("  repeated string tag_ids = 9;", "  string tag_ids = 9;",
        "message backend_configuration.AdhocTask field 9 'tag_ids': repeated -> singular")]
    [TestCase("  ExecutionRule execution_rule = 18;", "  ReminderRepeat execution_rule = 18;",
        "message backend_configuration.AdhocTask field 18 'execution_rule': type backend_configuration.ExecutionRule -> backend_configuration.ReminderRepeat")]
    [TestCase("  oneof kind {\n    PhotoMeta meta = 1;\n    bytes chunk = 2;\n  }", "  PhotoMeta meta = 1;\n  bytes chunk = 2;",
        "message backend_configuration.PhotoChunk field 1 'meta': oneof 'kind' -> '(none)'")]
    [TestCase("  REMINDER_REPEAT_WEEKDAYS = 1;\n", "",
        "enum backend_configuration.ReminderRepeat value REMINDER_REPEAT_WEEKDAYS = 1: removed")]
    [TestCase("  TASK_SCOPE_MINE = 1;", "  TASK_SCOPE_ASSIGNED = 1;",
        "enum backend_configuration.TaskScope value TASK_SCOPE_MINE = 1: renamed to TASK_SCOPE_ASSIGNED")]
    [TestCase("  EXECUTION_RULE_EVERYONE = 1;", "  EXECUTION_RULE_EVERYONE = 2;",
        "enum backend_configuration.ExecutionRule value EXECUTION_RULE_EVERYONE: number 1 -> 2")]
    [TestCase("package backend_configuration;", "package adhoc.v2;",
        "package changed: 'backend_configuration' -> 'adhoc.v2'")]
    public void BreakingEdit_IsReported(string from, string to, string expected)
    {
        var breaks = ProtoContractDiff.FindBreakingChanges(Frozen, Edited(from, to));

        Assert.That(breaks, Does.Contain(expected), ProtoContractDiff.Describe(breaks));
    }

    [TestCase("  repeated AdhocComment comments = 26;", "  repeated AdhocComment comments = 26;\n  string team_id = 27;\n  repeated string group_ids = 28;",
        TestName = "AdditiveEdit_NewFields_Pass")]
    [TestCase("  rpc GetPhoto(GetPhotoRequest) returns (stream PhotoChunk);",
        "  rpc GetPhoto(GetPhotoRequest) returns (stream PhotoChunk);\n  rpc ListGroups(ListGroupsRequest) returns (ListGroupsResponse);",
        TestName = "AdditiveEdit_NewRpc_Pass")]
    [TestCase("message GetPhotoRequest { string photo_id = 1; }",
        "message GetPhotoRequest { string photo_id = 1; }\nmessage ListGroupsRequest { string property_id = 1; }\nmessage ListGroupsResponse { repeated WorkerRef groups = 1; }",
        TestName = "AdditiveEdit_NewMessages_Pass")]
    [TestCase("  TASK_SCOPE_CREATED_BY_ME = 4;", "  TASK_SCOPE_CREATED_BY_ME = 4;\n  TASK_SCOPE_OVERDUE = 5;",
        TestName = "AdditiveEdit_NewEnumValue_Pass")]
    [TestCase("  string title = 1;\n  string description = 2;", "  // the title\n  string title = 1 [json_name = \"title\"];\n  string description = 2;",
        TestName = "AdditiveEdit_CommentsAndFieldOptions_Pass")]
    public void AdditiveEdit_IsNotReported(string from, string to)
    {
        var breaks = ProtoContractDiff.FindBreakingChanges(Frozen, Edited(from, to));

        Assert.That(breaks, Is.Empty, ProtoContractDiff.Describe(breaks));
    }

    [Test]
    public void SeveralBreaks_AreAllListed()
    {
        var edited = FrozenSource
            .Replace("  bool archived = 24;\n", "")
            .Replace("  rpc Reopen(ReopenRequest) returns (TaskResponse);\n", "");

        var breaks = ProtoContractDiff.FindBreakingChanges(Frozen, ProtoContract.Parse(edited));

        Assert.That(breaks, Is.EquivalentTo(new[]
        {
            "rpc AdhocGrpc.Reopen: removed or renamed",
            "message backend_configuration.AdhocTask field 24 'archived': removed",
        }));
    }

    /// <summary>The frozen source with one edit applied, parsed as the "current" contract.</summary>
    private static ProtoContract Edited(string from, string to)
    {
        var source = FrozenSource;
        Assert.That(source, Does.Contain(from), "test edit does not match the frozen file");
        return ProtoContract.Parse(source.Replace(from, to));
    }
}
