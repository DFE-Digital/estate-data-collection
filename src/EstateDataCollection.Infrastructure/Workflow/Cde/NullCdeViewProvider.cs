using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Models.Data;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Infrastructure.Workflow.Cde;

/// <summary>
/// Pure Null Object implementation of <see cref="ICdeViewProvider"/> used when no CDE backend
/// is configured in the host. Always returns <see cref="CdeViewResponse.Unconfigured"/> without throwing
/// or exposing <c>IsAvailable</c> flags (ADR 0030).
/// </summary>
public sealed class NullCdeViewProvider : ICdeViewProvider
{
    public static NullCdeViewProvider Instance { get; } = new();

    public Task<Result<CdeViewResponse>> QueryViewAsync(
        CdeViewQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var address = string.IsNullOrWhiteSpace(request.ViewAddress) ? "(unspecified)" : request.ViewAddress;
        return Task.FromResult(Result<CdeViewResponse>.Success(
            CdeViewResponse.Unconfigured(address, WorkflowMessages.CdeViewProviderUnconfigured)));
    }
}
