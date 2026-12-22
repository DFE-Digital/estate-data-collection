using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Typed workflow context item carrying the active <see cref="SubmissionSession"/>
/// (including <see cref="SubmissionSession.OwnerOrgKey"/>) for workflow steps and <c>CanRun</c> security guards.
/// </summary>
public sealed record SubmissionSessionContextItem(
    SubmissionSession Session) : IWorkflowContextItem;
