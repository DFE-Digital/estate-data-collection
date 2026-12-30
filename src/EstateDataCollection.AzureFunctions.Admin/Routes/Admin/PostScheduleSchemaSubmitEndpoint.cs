using System.Globalization;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Schemas.GetSchemaDetail;
using EstateDataCollection.Application.UseCases.Schemas.ScheduleSchema;
using EstateDataCollection.AzureFunctions.Admin.Helpers;
using EstateDataCollection.AzureFunctions.Admin.PageBase;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Domain.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace EstateDataCollection.AzureFunctions.Admin.Routes.Admin;

public sealed class PostScheduleSchemaSubmitEndpoint(
    IUseCase<ScheduleSchemaResult, ScheduleSchemaRequest> scheduleUseCase,
    IUseCase<SchemaVersionDetail, GetSchemaDetailRequest> getSchemaDetailUseCase,
    RazorComponentRenderer renderer,
    FunctionEndpointInstrumentation? instrumentation = null
) : FunctionPageBase(renderer, instrumentation)
{
    public const string EndpointName = "AdminUiScheduleSchemaSubmit";

    [Function(EndpointName)]
    public async Task<IActionResult> HandleAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, nameof(HttpMethods.Post),
            Route = AppRoutes.AdminUi.Templates.SchemaSchedule)]
        HttpRequest http,
        string schemaName,
        int version,
        CancellationToken cancellationToken)
    {
        InstrumentInvoked(EndpointName, $"{schemaName} v{version}");

        var form = await ReadFormSafeAsync(http, cancellationToken);
        var lifecycleActionRaw = form["lifecycleAction"].ToString().Trim();
        var lifecycleAction = SchemaLifecycleAction.Schedule;

        var effectiveFromRaw = form["effectiveFromUtc"].ToString().Trim();
        var effectiveToRaw = form["effectiveToUtc"].ToString().Trim();
        var requestedProp = form["identifierProperty"].ToString().Trim();
        var requestedLabel = form["identifierLabel"].ToString().Trim();
        var conflictResolutionRaw = form["conflictResolution"].ToString().Trim();
        var confirmMissingEffectiveDateRaw = form["confirmMissingEffectiveDate"].ToString().Trim();
        var confirmMissingEffectiveDate = string.Equals(confirmMissingEffectiveDateRaw, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(confirmMissingEffectiveDateRaw, "on", StringComparison.OrdinalIgnoreCase);

        var validationErrors = new List<ValidationError>();
        if (!string.IsNullOrWhiteSpace(lifecycleActionRaw))
        {
            if (Enum.TryParse<SchemaLifecycleAction>(lifecycleActionRaw, ignoreCase: true, out var parsedAction)
                && Enum.IsDefined(parsedAction))
            {
                lifecycleAction = parsedAction;
            }
            else
            {
                validationErrors.Add(new ValidationError(
                    "lifecycleAction",
                    SchemaValidationMessages.UnsupportedLifecycleAction(lifecycleActionRaw)));
            }
        }

        ActiveVersionConflictResolution? conflictResolution = null;
        if (!string.IsNullOrWhiteSpace(conflictResolutionRaw))
        {
            if (Enum.TryParse<ActiveVersionConflictResolution>(conflictResolutionRaw, ignoreCase: true, out var parsedResolution)
                && Enum.IsDefined(parsedResolution))
            {
                conflictResolution = parsedResolution;
            }
            else
            {
                validationErrors.Add(new ValidationError(
                    "conflictResolution",
                    SchemaValidationMessages.UnsupportedConflictResolution(conflictResolutionRaw)));
            }
        }

        var identifierConfig = WorkbenchFormParser.ParseIdentifierConfig(form, validationErrors);
        var contractPoliciesForm = WorkbenchFormParser.ParseContractPoliciesFormValues(form);
        var filePolicyForm = contractPoliciesForm.FilePolicy;
        var filePolicy = WorkbenchFormParser.ParseFilePolicy(form, validationErrors);
        var hasAnyValidationPolicyForm = WorkbenchFormParser.HasValidationPolicyFormFields(form);
        var hasAllValidationPolicyForm = WorkbenchFormParser.HasAllValidationPolicyFormFields(form);
        var validationPolicyPatch = hasAnyValidationPolicyForm
            ? WorkbenchFormParser.ParseValidationPolicyPatch(form, validationErrors)
            : null;
        var resolvedValidationPolicy = hasAllValidationPolicyForm && validationPolicyPatch is { HasAnyOverride: true }
            ? validationPolicyPatch.ApplyTo(null)
            : null;
        var resolvedValidationPolicyPatch = !hasAllValidationPolicyForm && validationPolicyPatch is { HasAnyOverride: true }
            ? validationPolicyPatch
            : null;
        var clearValidationPolicy = hasAllValidationPolicyForm && validationPolicyPatch is null;

        DateTimeOffset? effectiveFromUtc = null;
        DateTimeOffset? effectiveToUtc = null;

        if (!string.IsNullOrWhiteSpace(effectiveFromRaw))
        {
            if (DateTimeOffset.TryParse(
                    effectiveFromRaw,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsedFrom))
            {
                effectiveFromUtc = parsedFrom;
            }
            else
            {
                validationErrors.Add(new ValidationError(
                    "effectiveFromUtc",
                    AdminUiMessages.EffectiveFromInvalidUtc));
            }
        }

        if (!string.IsNullOrWhiteSpace(effectiveToRaw))
        {
            if (DateTimeOffset.TryParse(
                    effectiveToRaw,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsedTo))
            {
                effectiveToUtc = parsedTo;
            }
            else
            {
                validationErrors.Add(new ValidationError(
                    "effectiveToUtc",
                    AdminUiMessages.EffectiveToInvalidUtc));
            }
        }

        if (validationErrors.Count > 0)
        {
            return await RenderFailureAsync(
                Error.Validation("Schedule.InvalidInput", AdminUiMessages.InvalidScheduleInput, validationErrors),
                StatusCodes.Status422UnprocessableEntity);
        }

        var result = await scheduleUseCase.ExecuteAsync(
            new ScheduleSchemaRequest(
                SchemaName: schemaName,
                Version: version,
                EffectiveFromUtc: effectiveFromUtc,
                EffectiveToUtc: effectiveToUtc,
                LifecycleAction: lifecycleAction,
                IdentifierConfig: identifierConfig,
                ValidationPolicy: resolvedValidationPolicy,
                ConflictResolution: conflictResolution,
                ConfirmMissingEffectiveDate: confirmMissingEffectiveDate,
                FilePolicy: filePolicy)
            {
                ValidationPolicyPatch = resolvedValidationPolicyPatch,
                ClearValidationPolicy = clearValidationPolicy
            },
            cancellationToken);

        if (result.IsFailure)
        {
            return await RenderFailureAsync(result.Error, MapErrorToStatusCode(result.Error));
        }

        InstrumentCompleted(EndpointName, StatusCodes.Status302Found);
        return new RedirectResult(
            AppRoutes.AdminUi.SchemaDetail(schemaName, version, notice: "scheduled"),
            permanent: false);

        async Task<IActionResult> RenderFailureAsync(Error error, int statusCode)
        {
            var detailResult = await getSchemaDetailUseCase.ExecuteAsync(
                new GetSchemaDetailRequest(
                    SchemaName: schemaName,
                    Version: version,
                    IncludeUnscheduled: true,
                    IncludeRawJsonSchema: false,
                    IncludeUpcoming: true,
                    IncludeRetired: true),
                cancellationToken);

            var meta = CreatePageMeta(http, AdminUiMessages.ScheduleSchemaTitle(schemaName, version), activeNav: "schemas");
            var availableProperties = detailResult.IsSuccess
                ? IdentifierPropertyDiscovery.FromFieldDescriptors(detailResult.Value.Fields)
                : [];
            var (mode, selectedProperty, pointer, label) = ParsedWorkbenchInput.ResolveUiSelection(
                identifierConfig,
                availableProperties,
                string.IsNullOrWhiteSpace(requestedProp) ? null : requestedProp,
                string.IsNullOrWhiteSpace(requestedLabel) ? null : requestedLabel);

            var model = new ScheduleSchemaViewModel(
                Page: meta,
                SchemaName: schemaName,
                Version: version,
                Detail: detailResult.IsSuccess ? detailResult.Value : null,
                SelectedAction: lifecycleAction,
                EffectiveFromInput: effectiveFromRaw,
                EffectiveToInput: effectiveToRaw,
                IdentifierMode: mode,
                IdentifierProperty: selectedProperty,
                IdentifierPointer: pointer,
                IdentifierLabel: label,
                IdentifierRequired: detailResult.IsSuccess ? detailResult.Value.IdentifierConfig?.Required : null,
                AvailableIdentifierProperties: availableProperties,
                PageError: error,
                SelectedConflictResolution: conflictResolution,
                ConfirmMissingEffectiveDate: confirmMissingEffectiveDate,
                FilePolicyForm: filePolicyForm,
                ContractPoliciesForm: contractPoliciesForm);

            return await RenderPageAsync<ScheduleSchemaPage, ScheduleSchemaViewModel>(
                EndpointName,
                model,
                statusCode);
        }
    }
}
