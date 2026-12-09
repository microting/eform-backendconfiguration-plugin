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
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Google.Protobuf.Reflection;

namespace BackendConfiguration.Pn.Test.GrpcServices;

/// <summary>
/// The wire-relevant shape of one .proto file: services, messages and enums keyed by
/// full name. Built either from a compiled <see cref="FileDescriptor"/> (what the server
/// speaks today) or from .proto source text (a frozen contract an installed app was built
/// from), so the two can be diffed with <see cref="ProtoContractDiff"/>.
/// </summary>
internal sealed class ProtoContract
{
    internal sealed record Method(string Name, string InputType, string OutputType, bool ClientStreaming, bool ServerStreaming);

    /// <param name="Type">A scalar keyword ("string", "int32", ...) or a message/enum full name.</param>
    /// <param name="Oneof">The containing real oneof, or null. Proto3 "optional" synthetic oneofs are not oneofs here.</param>
    /// <param name="Optional">Declared with proto3 <c>optional</c> (explicit presence).</param>
    internal sealed record Field(string Name, int Number, string Type, bool Repeated, string? Oneof, bool Optional);

    public string Package { get; private set; } = "";
    public Dictionary<string, List<Method>> Services { get; } = new();
    public Dictionary<string, List<Field>> Messages { get; } = new();
    public Dictionary<string, Dictionary<string, int>> Enums { get; } = new();

    // ---------------------------------------------------------------------
    // From a compiled descriptor
    // ---------------------------------------------------------------------

    public static ProtoContract FromDescriptor(FileDescriptor file)
    {
        var contract = new ProtoContract { Package = file.Package };

        foreach (var service in file.Services)
        {
            contract.Services[service.Name] = service.Methods
                .Select(m => new Method(m.Name, m.InputType.FullName, m.OutputType.FullName, m.IsClientStreaming, m.IsServerStreaming))
                .ToList();
        }

        foreach (var e in file.EnumTypes)
        {
            AddEnum(contract, e);
        }

        foreach (var message in file.MessageTypes)
        {
            AddMessage(contract, message);
        }

        return contract;
    }

    private static void AddEnum(ProtoContract contract, EnumDescriptor e) =>
        contract.Enums[e.FullName] = e.Values.ToDictionary(v => v.Name, v => v.Number);

    private static void AddMessage(ProtoContract contract, MessageDescriptor message)
    {
        contract.Messages[message.FullName] = message.Fields.InFieldNumberOrder()
            .Select(f => new Field(
                f.Name,
                f.FieldNumber,
                TypeName(f),
                f.IsRepeated,
                f.RealContainingOneof?.Name,
                f.ContainingOneof is { IsSynthetic: true }))
            .ToList();

        foreach (var nested in message.NestedTypes)
        {
            AddMessage(contract, nested);
        }

        foreach (var e in message.EnumTypes)
        {
            AddEnum(contract, e);
        }
    }

    private static string TypeName(FieldDescriptor field) => field.FieldType switch
    {
        FieldType.Message or FieldType.Group => field.MessageType.FullName,
        FieldType.Enum => field.EnumType.FullName,
        _ => field.FieldType.ToString().ToLowerInvariant(),
    };

    // ---------------------------------------------------------------------
    // From .proto source text
    // ---------------------------------------------------------------------

    // FieldType.ToString().ToLowerInvariant() yields exactly these keywords.
    private static readonly HashSet<string> Scalars =
    [
        "double", "float", "int64", "uint64", "int32", "fixed64", "fixed32", "bool", "string",
        "bytes", "uint32", "sfixed32", "sfixed64", "sint32", "sint64",
    ];

    /// <summary>
    /// Parses the proto3 subset the plugin's contracts use: package, imports, options,
    /// services with (streaming) rpcs, enums, and messages with scalar/message/enum/repeated
    /// fields, oneofs, nested types and reserved ranges. Anything else (map fields, extensions,
    /// groups) throws, so an unsupported construct can never be silently skipped.
    /// </summary>
    public static ProtoContract Parse(string source)
    {
        var parser = new Parser(Tokenize(source));
        var contract = parser.ParseFile();
        parser.ResolveTypes(contract);
        return contract;
    }

    private static List<string> Tokenize(string source)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + 2;
            }
            else if (c == '"' || c == '\'')
            {
                var start = i++;
                while (i < source.Length && source[i] != c)
                {
                    if (source[i] == '\\') i++;
                    i++;
                }
                tokens.Add(source.Substring(start, Math.Min(i + 1, source.Length) - start));
                i++;
            }
            else if (char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-')
            {
                var start = i;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_' || source[i] == '.' || source[i] == '-')) i++;
                tokens.Add(source[start..i]);
            }
            else
            {
                tokens.Add(c.ToString());
                i++;
            }
        }
        return tokens;
    }

    private sealed class Parser(List<string> tokens)
    {
        private int _pos;
        private string _package = "";

        // Unresolved type references per field, resolved once every type is known.
        private readonly List<(string Message, int Index, string RawType)> _fieldRefs = [];
        private readonly List<(string Service, int Index, string RawInput, string RawOutput)> _methodRefs = [];

        private string? Peek => _pos < tokens.Count ? tokens[_pos] : null;

        private string Next()
        {
            if (_pos >= tokens.Count) throw new FormatException("Unexpected end of .proto source.");
            return tokens[_pos++];
        }

        private void Expect(string token)
        {
            var actual = Next();
            if (actual != token) throw new FormatException($"Expected '{token}' but found '{actual}' (token {_pos}).");
        }

        private void SkipStatement()
        {
            var depth = 0;
            while (true)
            {
                var t = Next();
                if (t is "{" or "[" or "(") depth++;
                else if (t is "}" or "]" or ")") depth--;
                else if (t == ";" && depth == 0) return;
            }
        }

        public ProtoContract ParseFile()
        {
            var contract = new ProtoContract();
            while (Peek != null)
            {
                switch (Next())
                {
                    case "syntax":
                    case "import":
                    case "option":
                        SkipStatement();
                        break;
                    case "package":
                        _package = Next();
                        Expect(";");
                        break;
                    case "service":
                        ParseService(contract);
                        break;
                    case "message":
                        ParseMessage(contract, _package);
                        break;
                    case "enum":
                        ParseEnum(contract, _package);
                        break;
                    case ";":
                        break;
                    case var other:
                        throw new FormatException($"Unsupported top-level construct '{other}'.");
                }
            }
            contract.Package = _package;
            return contract;
        }

        private void ParseService(ProtoContract contract)
        {
            var name = Next();
            var methods = new List<Method>();
            contract.Services[name] = methods;
            Expect("{");
            while (Peek != "}")
            {
                var keyword = Next();
                if (keyword == "option")
                {
                    SkipStatement();
                    continue;
                }
                if (keyword == ";") continue;
                if (keyword != "rpc") throw new FormatException($"Unsupported service member '{keyword}'.");

                var rpcName = Next();
                Expect("(");
                var clientStreaming = Peek == "stream" && Next() == "stream";
                var input = Next();
                Expect(")");
                Expect("returns");
                Expect("(");
                var serverStreaming = Peek == "stream" && Next() == "stream";
                var output = Next();
                Expect(")");
                if (Peek == "{")
                {
                    Next();
                    while (Peek != "}") SkipStatement();
                    Next();
                }
                else
                {
                    Expect(";");
                }

                _methodRefs.Add((name, methods.Count, input, output));
                methods.Add(new Method(rpcName, input, output, clientStreaming, serverStreaming));
            }
            Expect("}");
        }

        private void ParseEnum(ProtoContract contract, string scope)
        {
            var fullName = $"{scope}.{Next()}";
            var values = new Dictionary<string, int>();
            contract.Enums[fullName] = values;
            Expect("{");
            while (Peek != "}")
            {
                var token = Next();
                if (token is "option" or "reserved")
                {
                    SkipStatement();
                    continue;
                }
                if (token == ";") continue;

                Expect("=");
                values[token] = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture);
                SkipStatement(); // optional [options] then ';'
            }
            Expect("}");
        }

        private void ParseMessage(ProtoContract contract, string scope)
        {
            var fullName = $"{scope}.{Next()}";
            var fields = new List<Field>();
            contract.Messages[fullName] = fields;
            Expect("{");
            ParseMessageBody(contract, fullName, fields, oneof: null);
            Expect("}");
        }

        private void ParseMessageBody(ProtoContract contract, string fullName, List<Field> fields, string? oneof)
        {
            while (Peek != "}")
            {
                var token = Next();
                switch (token)
                {
                    case ";":
                        continue;
                    case "option":
                    case "reserved":
                        SkipStatement();
                        continue;
                    case "message" when oneof == null:
                        ParseMessage(contract, fullName);
                        continue;
                    case "enum" when oneof == null:
                        ParseEnum(contract, fullName);
                        continue;
                    case "oneof" when oneof == null:
                        var oneofName = Next();
                        Expect("{");
                        ParseMessageBody(contract, fullName, fields, oneofName);
                        Expect("}");
                        continue;
                    case "map":
                    case "extensions":
                    case "extend":
                    case "group":
                        throw new FormatException($"'{token}' is not supported by ProtoContract.Parse ({fullName}).");
                }

                var repeated = token == "repeated";
                var optional = token == "optional";
                var type = repeated || optional ? Next() : token;

                var name = Next();
                Expect("=");
                var number = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture);
                SkipStatement(); // optional [options] then ';'

                _fieldRefs.Add((fullName, fields.Count, type));
                fields.Add(new Field(name, number, type, repeated, oneof, optional));
            }
        }

        public void ResolveTypes(ProtoContract contract)
        {
            foreach (var (message, index, raw) in _fieldRefs)
            {
                var field = contract.Messages[message][index];
                contract.Messages[message][index] = field with { Type = Resolve(contract, message, raw) };
            }

            foreach (var (service, index, rawInput, rawOutput) in _methodRefs)
            {
                var method = contract.Services[service][index];
                contract.Services[service][index] = method with
                {
                    InputType = Resolve(contract, _package, rawInput),
                    OutputType = Resolve(contract, _package, rawOutput),
                };
            }
        }

        /// <summary>Protobuf scoping: innermost enclosing scope first, then outwards.</summary>
        private static string Resolve(ProtoContract contract, string scope, string raw)
        {
            if (Scalars.Contains(raw)) return raw;
            if (raw.StartsWith('.')) return raw[1..];

            for (var s = scope; s.Length > 0; s = s.Contains('.') ? s[..s.LastIndexOf('.')] : "")
            {
                var candidate = $"{s}.{raw}";
                if (contract.Messages.ContainsKey(candidate) || contract.Enums.ContainsKey(candidate)) return candidate;
            }

            // Imported types (google.protobuf.Timestamp) are written fully qualified.
            return raw;
        }
    }
}

/// <summary>
/// Lists every change from <c>frozen</c> to <c>current</c> that an app built from
/// <c>frozen</c> cannot survive. Additions (new rpcs, messages, fields, enum values)
/// are never reported.
/// </summary>
internal static class ProtoContractDiff
{
    public static List<string> FindBreakingChanges(ProtoContract frozen, ProtoContract current)
    {
        var breaks = new List<string>();

        if (frozen.Package != current.Package)
        {
            breaks.Add($"package changed: '{frozen.Package}' -> '{current.Package}'");
        }

        foreach (var (serviceName, frozenMethods) in frozen.Services)
        {
            if (!current.Services.TryGetValue(serviceName, out var currentMethods))
            {
                breaks.Add($"service {serviceName}: removed or renamed");
                continue;
            }

            foreach (var method in frozenMethods)
            {
                var live = currentMethods.SingleOrDefault(m => m.Name == method.Name);
                if (live == null)
                {
                    breaks.Add($"rpc {serviceName}.{method.Name}: removed or renamed");
                    continue;
                }

                if (live.InputType != method.InputType)
                    breaks.Add($"rpc {serviceName}.{method.Name}: request type {method.InputType} -> {live.InputType}");
                if (live.OutputType != method.OutputType)
                    breaks.Add($"rpc {serviceName}.{method.Name}: response type {method.OutputType} -> {live.OutputType}");
                if (live.ClientStreaming != method.ClientStreaming)
                    breaks.Add($"rpc {serviceName}.{method.Name}: client streaming {method.ClientStreaming} -> {live.ClientStreaming}");
                if (live.ServerStreaming != method.ServerStreaming)
                    breaks.Add($"rpc {serviceName}.{method.Name}: server streaming {method.ServerStreaming} -> {live.ServerStreaming}");
            }
        }

        foreach (var (messageName, frozenFields) in frozen.Messages)
        {
            if (!current.Messages.TryGetValue(messageName, out var currentFields))
            {
                breaks.Add($"message {messageName}: removed or renamed");
                continue;
            }

            foreach (var field in frozenFields)
            {
                var label = $"message {messageName} field {field.Number} '{field.Name}'";
                var live = currentFields.SingleOrDefault(f => f.Number == field.Number);
                if (live == null)
                {
                    var moved = currentFields.SingleOrDefault(f => f.Name == field.Name);
                    breaks.Add(moved == null
                        ? $"{label}: removed"
                        : $"{label}: renumbered to {moved.Number}");
                    continue;
                }

                if (live.Name != field.Name)
                    breaks.Add($"{label}: renamed to '{live.Name}'");
                if (live.Type != field.Type)
                    breaks.Add($"{label}: type {field.Type} -> {live.Type}");
                if (live.Repeated != field.Repeated)
                    breaks.Add($"{label}: {(field.Repeated ? "repeated" : "singular")} -> {(live.Repeated ? "repeated" : "singular")}");
                if (live.Optional != field.Optional)
                    breaks.Add($"{label}: presence {(field.Optional ? "explicit" : "implicit")} -> {(live.Optional ? "explicit" : "implicit")}");
                if (live.Oneof != field.Oneof)
                    breaks.Add($"{label}: oneof '{field.Oneof ?? "(none)"}' -> '{live.Oneof ?? "(none)"}'");
            }
        }

        foreach (var (enumName, frozenValues) in frozen.Enums)
        {
            if (!current.Enums.TryGetValue(enumName, out var currentValues))
            {
                breaks.Add($"enum {enumName}: removed or renamed");
                continue;
            }

            foreach (var (valueName, number) in frozenValues)
            {
                if (!currentValues.TryGetValue(valueName, out var liveNumber))
                {
                    string? renamedTo = currentValues.FirstOrDefault(v => v.Value == number).Key;
                    breaks.Add(renamedTo == null
                        ? $"enum {enumName} value {valueName} = {number}: removed"
                        : $"enum {enumName} value {valueName} = {number}: renamed to {renamedTo}");
                }
                else if (liveNumber != number)
                {
                    breaks.Add($"enum {enumName} value {valueName}: number {number} -> {liveNumber}");
                }
            }
        }

        return breaks;
    }

    public static string Describe(IReadOnlyCollection<string> breaks)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{breaks.Count} breaking change(s) against the frozen contract:");
        foreach (var b in breaks) sb.AppendLine($"  - {b}");
        return sb.ToString();
    }
}
