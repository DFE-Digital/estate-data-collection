using EstateDataCollection.Application.Models.Cde;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Cde;

/// <summary>
/// Pluggable backend connector for <see cref="ICdeViewProvider"/> (e.g. hosted Blob CSV/JSON tables
/// today via <c>blob-static</c>, or future Databricks / Fabric / HTTP connectors).
/// Coordinated by <c>CompositeCdeViewProvider</c> so individual views can migrate between connectors
/// via configuration without schema changes.
/// </summary>
public interface ICdeViewConnector
{
    /// <summary>
    /// Stable lowercase connector identifier used in <c>CdeView:ViewRoutes</c>, explicit query
    /// <c>connector</c> properties, and URI prefixes (e.g. <c>blob-static</c>).
    /// </summary>
    string ConnectorName { get; }

    /// <summary>
    /// Resolution precedence when no explicit connector or route matches (lower value evaluated first).
    /// </summary>
    int Priority { get; }

    /// <summary>
    /// Determines whether this connector can serve the supplied query request.
    /// </summary>
    bool CanHandle(CdeViewQueryRequest request);

    /// <summary>
    /// Queries the view from this connector and returns a disposable <see cref="CdeViewResponse"/>.
    /// </summary>
    Task<Result<CdeViewResponse>> QueryViewAsync(
        CdeViewQueryRequest request,
        CancellationToken cancellationToken = default);
}
