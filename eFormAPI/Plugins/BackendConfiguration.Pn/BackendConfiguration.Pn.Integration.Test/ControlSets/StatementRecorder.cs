#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// Keeps every command a context sends: its text and its parameters as "name=value". EF calls
/// <see cref="CommandInitialized"/> once per command, after the text and the parameters are set and before it runs,
/// for reads, writes and scalars, sync and async alike.
/// </summary>
public sealed class StatementRecorder : DbCommandInterceptor
{
    /// <summary>One command: its text and its parameters as "name=value".</summary>
    public sealed record Statement(string Text, IReadOnlyList<string> Parameters)
    {
        /// <summary>Whether the text or any parameter contains <paramref name="value"/>.</summary>
        public bool Names(string value) =>
            Text.Contains(value, StringComparison.Ordinal)
            || Parameters.Any(x => x.Contains(value, StringComparison.Ordinal));

        public override string ToString() => $"{Text} [{string.Join(", ", Parameters)}]";
    }

    private readonly ConcurrentQueue<Statement> _statements = new();

    public IReadOnlyList<Statement> All => _statements.ToArray();

    public void Clear() => _statements.Clear();

    public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
    {
        _statements.Enqueue(new Statement(result.CommandText, result.Parameters.Cast<DbParameter>()
            .Select(x => $"{x.ParameterName}={Convert.ToString(x.Value, CultureInfo.InvariantCulture)}").ToArray()));
        return result;
    }
}
