using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Domain.Cde;

namespace EstateDataCollection.Application.Models.Data;

/// <summary>
/// Disposable response wrapper returned by <see cref="ICdeViewProvider.QueryViewAsync"/>.
/// Callers must dispose via <c>await using</c> to release underlying dataset streams.
/// </summary>
public sealed class CdeViewResponse : IAsyncDisposable
{
    private CdeViewResponse(
        CdeViewResponseStatus status,
        string viewAddress,
        ICdeDataset? dataset,
        string? message)
    {
        Status = status;
        ViewAddress = viewAddress;
        Dataset = dataset;
        Message = message;
    }

    public CdeViewResponseStatus Status { get; }

    public string ViewAddress { get; }

    public ICdeDataset? Dataset { get; }

    public string? Message { get; }

    public static CdeViewResponse Found(string viewAddress, ICdeDataset dataset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewAddress);
        ArgumentNullException.ThrowIfNull(dataset);
        return new CdeViewResponse(CdeViewResponseStatus.Found, viewAddress, dataset, null);
    }

    public static CdeViewResponse Empty(string viewAddress, ICdeDataset? dataset = null, string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewAddress);
        return new CdeViewResponse(CdeViewResponseStatus.Empty, viewAddress, dataset, message);
    }

    public static CdeViewResponse Unconfigured(string viewAddress, string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewAddress);
        return new CdeViewResponse(CdeViewResponseStatus.Unconfigured, viewAddress, null, message);
    }

    public static CdeViewResponse Unavailable(string viewAddress, string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewAddress);
        return new CdeViewResponse(CdeViewResponseStatus.Unavailable, viewAddress, null, message);
    }

    public ValueTask DisposeAsync()
    {
        return Dataset is not null ? Dataset.DisposeAsync() : ValueTask.CompletedTask;
    }
}
