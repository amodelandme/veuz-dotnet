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
    public HashSet<GraphEdge> Incoming { get; } = [];
    public HashSet<GraphEdge> Outgoing { get; } = [];
    public double? Stability => Incoming.Count + Outgoing.Count == 0 ? null
        : (double)Incoming.Count / (Incoming.Count + Outgoing.Count);
}
