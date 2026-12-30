using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Submissions;

/// <summary>
/// Parameter object encapsulating all inputs required to persist a draft chunk and merged snapshot.
/// </summary>
public sealed record SaveDraftCommand(
    Guid SubmissionId,
    string RawPayloadJson,
    IReadOnlyList<KeyedArrayMergeRule>? KeyedArrayRules = null);

/// <summary>
/// Parameter object encapsulating all inputs required to promote a finalised submission to Processed Storage,
/// replacing the cascading multi-overload signature on <see cref="ISubmissionInfrastructure"/>.
/// </summary>
public sealed record PromoteSubmissionCommand(
    Guid SubmissionId,
    string? IdentifierType,
    string? IdentifierValue,
    string SchemaName,
    int SchemaVersion,
    bool UpdateIdentifierIndex = false,
    string? ResolvedSemanticVersion = null,
    string? OverridePayloadJson = null);

/// <summary>
/// Optional command-based extension interface implemented by <c>BlobSubmissionInfrastructure</c>
/// so production callers dispatch through parameter objects while legacy mocks continue working seamlessly.
/// </summary>
public interface ICommandSubmissionInfrastructure : ISubmissionInfrastructure
{
    Task<Result> SaveDraftAsync(SaveDraftCommand command, CancellationToken cancellationToken = default);
    Task<Result<string>> PromoteAsync(PromoteSubmissionCommand command, CancellationToken cancellationToken = default);
}

public static class SubmissionInfrastructureCommandExtensions
{
    public static Task<Result> SaveDraftAsync(
        this ISubmissionInfrastructure infrastructure,
        SaveDraftCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(infrastructure);
        ArgumentNullException.ThrowIfNull(command);

        if (infrastructure is ICommandSubmissionInfrastructure commandInfra)
        {
            return commandInfra.SaveDraftAsync(command, cancellationToken);
        }

        return command.KeyedArrayRules is { Count: > 0 }
            ? infrastructure.SaveDraftPayloadAsync(command.SubmissionId, command.RawPayloadJson, command.KeyedArrayRules, cancellationToken)
            : infrastructure.SaveDraftPayloadAsync(command.SubmissionId, command.RawPayloadJson, cancellationToken);
    }

    public static Task<Result<string>> PromoteAsync(
        this ISubmissionInfrastructure infrastructure,
        PromoteSubmissionCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(infrastructure);
        ArgumentNullException.ThrowIfNull(command);

        if (infrastructure is ICommandSubmissionInfrastructure commandInfra)
        {
            return commandInfra.PromoteAsync(command, cancellationToken);
        }

        if (command.OverridePayloadJson is not null)
        {
            return infrastructure.PromoteToProcessedAsync(
                command.SubmissionId,
                command.IdentifierType,
                command.IdentifierValue,
                command.SchemaName,
                command.SchemaVersion,
                command.UpdateIdentifierIndex,
                command.ResolvedSemanticVersion,
                command.OverridePayloadJson,
                cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(command.ResolvedSemanticVersion))
        {
            return infrastructure.PromoteToProcessedAsync(
                command.SubmissionId,
                command.IdentifierType,
                command.IdentifierValue,
                command.SchemaName,
                command.SchemaVersion,
                command.UpdateIdentifierIndex,
                command.ResolvedSemanticVersion,
                cancellationToken);
        }

        if (command.UpdateIdentifierIndex)
        {
            return infrastructure.PromoteToProcessedAsync(
                command.SubmissionId,
                command.IdentifierType,
                command.IdentifierValue,
                command.SchemaName,
                command.SchemaVersion,
                updateIdentifierIndex: true,
                cancellationToken);
        }

        return infrastructure.PromoteToProcessedAsync(
            command.SubmissionId,
            command.IdentifierType,
            command.IdentifierValue,
            command.SchemaName,
            command.SchemaVersion,
            cancellationToken);
    }
}
