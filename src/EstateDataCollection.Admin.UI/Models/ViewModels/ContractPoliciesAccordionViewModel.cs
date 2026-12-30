using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record ContractPoliciesFormValues(
    ValidationPolicyFormValues? ValidationPolicy = null,
    WorkflowStepsPolicyFormValues? WorkflowStepsPolicy = null,
    DraftMergePolicyFormValues? DraftMergePolicy = null,
    ServerEnvelopePolicyFormValues? ServerEnvelopePolicy = null,
    FilePolicyFormValues? FilePolicy = null,
    DialectOptionsPolicyFormValues? DialectOptionsPolicy = null)
{
    public static ContractPoliciesFormValues FromDomain(
        SchemaValidationPolicy? validationPolicy,
        SchemaFilePolicy? filePolicy)
    {
        return new ContractPoliciesFormValues(
            ValidationPolicy: ValidationPolicyFormValues.FromDomain(validationPolicy),
            WorkflowStepsPolicy: WorkflowStepsPolicyFormValues.FromDomain(validationPolicy),
            DraftMergePolicy: DraftMergePolicyFormValues.FromDomain(validationPolicy),
            ServerEnvelopePolicy: ServerEnvelopePolicyFormValues.FromDomain(validationPolicy),
            FilePolicy: FilePolicyFormValues.FromDomain(filePolicy),
            DialectOptionsPolicy: DialectOptionsPolicyFormValues.FromDomain(validationPolicy));
    }
}

public sealed record ContractPoliciesAccordionViewModel(
    string AccordionId,
    ValidationPolicyFieldsetViewModel ValidationPolicy,
    string ValidationSectionCssClass,
    WorkflowStepsPolicyFieldsetViewModel WorkflowStepsPolicy,
    string WorkflowStepsSectionCssClass,
    DraftMergePolicyFieldsetViewModel DraftMergePolicy,
    string DraftMergeSectionCssClass,
    ServerEnvelopePolicyFieldsetViewModel ServerEnvelopePolicy,
    string ServerEnvelopeSectionCssClass,
    FilePolicyFieldsetViewModel FilePolicy,
    string FilePolicySectionCssClass,
    DialectOptionsPolicyFieldsetViewModel DialectOptionsPolicy,
    string DialectOptionsSectionCssClass,
    int ConfiguredPolicyCount,
    string HeadingBadgeText,
    bool HasConfiguredPolicies)
{
    private const string CollapsedSectionClass = "govuk-accordion__section";
    private const string ExpandedSectionClass = "govuk-accordion__section govuk-accordion__section--expanded";

    public static ContractPoliciesAccordionViewModel Create(
        string accordionId,
        ContractPoliciesFormValues? policies,
        FilePolicyFormValues? fallbackFilePolicy = null,
        Error? pageError = null)
    {
        var effectiveFileForm = policies?.FilePolicy ?? fallbackFilePolicy;

        var validationVm = ValidationPolicyFieldsetViewModel.Create(policies?.ValidationPolicy);
        var workflowStepsVm = WorkflowStepsPolicyFieldsetViewModel.Create(policies?.WorkflowStepsPolicy);
        var draftMergeVm = DraftMergePolicyFieldsetViewModel.Create(policies?.DraftMergePolicy);
        var serverEnvelopeVm = ServerEnvelopePolicyFieldsetViewModel.Create(policies?.ServerEnvelopePolicy);
        var filePolicyVm = FilePolicyFieldsetViewModel.Create(effectiveFileForm);
        var dialectOptionsVm = DialectOptionsPolicyFieldsetViewModel.Create(policies?.DialectOptionsPolicy);

        var errorPaths = pageError?.ValidationErrors
            .Select(e => e.PropertyPath ?? string.Empty)
            .ToArray() ?? [];

        var expandValidation = !validationVm.IsDefault || HasMatchingError(errorPaths,
            "validationPolicyFailOnMinimumSeverity",
            "validationPolicyCrossSubmissionDraftPolicy",
            "validationPolicyNumericToleranceOverride",
            "validationPolicy.failOnMinimumSeverity",
            "validationPolicy.crossSubmissionDraftPolicy",
            "validationPolicy.numericToleranceOverride");

        var expandWorkflowSteps = !workflowStepsVm.IsDefault || HasMatchingError(errorPaths,
            "workflowStep",
            "workflowSteps",
            "validationPolicy.steps");

        var expandDraftMerge = !draftMergeVm.IsDefault || HasMatchingError(errorPaths,
            "draftMerge",
            "validationPolicy.draftMergeStrategy",
            "validationPolicy.keyedArrayMergeRules");

        var expandServerEnvelope = !serverEnvelopeVm.IsDefault || HasMatchingError(errorPaths,
            "serverEnvelope",
            "validationPolicy.serverEnvelope");

        var expandFilePolicy = !filePolicyVm.IsDefault || HasMatchingError(errorPaths,
            "filePolicy");

        var expandDialectOptions = !dialectOptionsVm.IsDefault || HasMatchingError(errorPaths,
            "dialectOptions",
            "validationPolicy.dialectOptions");

        var configuredCount =
            (validationVm.IsDefault ? 0 : 1) +
            (workflowStepsVm.IsDefault ? 0 : 1) +
            (draftMergeVm.IsDefault ? 0 : 1) +
            (serverEnvelopeVm.IsDefault ? 0 : 1) +
            (filePolicyVm.IsDefault ? 0 : 1) +
            (dialectOptionsVm.IsDefault ? 0 : 1);

        var badgeText = configuredCount == 1
            ? "1 policy override active"
            : $"{configuredCount} policy overrides active";

        return new ContractPoliciesAccordionViewModel(
            AccordionId: accordionId,
            ValidationPolicy: validationVm,
            ValidationSectionCssClass: expandValidation ? ExpandedSectionClass : CollapsedSectionClass,
            WorkflowStepsPolicy: workflowStepsVm,
            WorkflowStepsSectionCssClass: expandWorkflowSteps ? ExpandedSectionClass : CollapsedSectionClass,
            DraftMergePolicy: draftMergeVm,
            DraftMergeSectionCssClass: expandDraftMerge ? ExpandedSectionClass : CollapsedSectionClass,
            ServerEnvelopePolicy: serverEnvelopeVm,
            ServerEnvelopeSectionCssClass: expandServerEnvelope ? ExpandedSectionClass : CollapsedSectionClass,
            FilePolicy: filePolicyVm,
            FilePolicySectionCssClass: expandFilePolicy ? ExpandedSectionClass : CollapsedSectionClass,
            DialectOptionsPolicy: dialectOptionsVm,
            DialectOptionsSectionCssClass: expandDialectOptions ? ExpandedSectionClass : CollapsedSectionClass,
            ConfiguredPolicyCount: configuredCount,
            HeadingBadgeText: badgeText,
            HasConfiguredPolicies: configuredCount > 0);
    }

    public static bool IsPolicyErrorPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return path.StartsWith("validationPolicy", StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith("workflowStep", StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith("draftMerge", StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith("serverEnvelope", StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith("filePolicy", StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith("dialectOptions", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasMatchingError(string[] errorPaths, params string[] prefixes)
    {
        foreach (var path in errorPaths)
        {
            foreach (var prefix in prefixes)
            {
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
