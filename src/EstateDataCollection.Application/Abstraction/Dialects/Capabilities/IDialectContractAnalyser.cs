using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Dialects.Capabilities;

/// <summary>
/// Opt-in dialect capability contributing CEL scope aliases, default static check severities,
/// and pre-promotion static contract consistency checks.
/// </summary>
public interface IDialectContractAnalyser
{
    private static readonly IReadOnlyDictionary<string, AnalyserCheckSeverity> EmptyCheckSeverities =
        new Dictionary<string, AnalyserCheckSeverity>(StringComparer.OrdinalIgnoreCase);

    ContractDialectCelScopeInfo? CelScopeInfo => null;

    IReadOnlyDictionary<string, AnalyserCheckSeverity> DefaultCheckSeverities => EmptyCheckSeverities;

    void AnalyseContract(ContractDialectAnalysisContext context);
}
