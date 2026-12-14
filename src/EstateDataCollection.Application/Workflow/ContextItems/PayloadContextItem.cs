using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;

namespace EstateDataCollection.Application.Workflow.ContextItems;

public sealed record PayloadContextItem(string RawPayloadJson) : IWorkflowContextItem;
