using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Veuz.Server.Analysis;

internal sealed class WireEnum<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase) where T : struct, Enum;

[JsonConverter(typeof(WireEnum<AnalysisStatus>))]
internal enum AnalysisStatus { Loading, Ready, NotApplicable, Error }

[JsonConverter(typeof(WireEnum<FindingSeverity>))]
internal enum FindingSeverity { Error, Warning }

[JsonConverter(typeof(WireEnum<FindingCategory>))]
internal enum FindingCategory { Compiler, Analyzer, Unused, Architecture }

internal sealed record AnalysisUpdate(AnalysisStatus Status, IReadOnlyList<Finding> Findings,
    IReadOnlyDictionary<string, GraphSymbol>? Symbols = null);

internal sealed record Finding(
    string Code, FindingSeverity Severity, FindingCategory Category, string Message, string SourceLocation,
    string? SymbolId = null, string? SuggestedFix = null)
{
    // Keep the chip ID bounded and single-line even for multiline analyzer messages.
    public string Id => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{Code}\0{Severity}\0{Category}\0{SourceLocation}\0{Message}")));
}

internal sealed record GraphEdge(string Id, string? RuleId);

internal sealed record GraphSymbol(string Label, string? SourceLocation)
{
    private readonly HashSet<GraphEdge> _incoming = [];
    private readonly HashSet<GraphEdge> _outgoing = [];
    public IReadOnlySet<GraphEdge> Incoming => _incoming;
    public IReadOnlySet<GraphEdge> Outgoing => _outgoing;

    public void Connect(string from, string to, GraphSymbol target, string? ruleId)
    {
        _outgoing.Add(new(to, ruleId));
        target._incoming.Add(new(from, ruleId));
    }

    public double? Stability => Incoming.Count + Outgoing.Count == 0 ? null
        : (double)Incoming.Count / (Incoming.Count + Outgoing.Count);
}
