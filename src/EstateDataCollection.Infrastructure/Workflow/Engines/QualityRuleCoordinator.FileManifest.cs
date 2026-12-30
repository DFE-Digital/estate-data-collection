using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Infrastructure.Workflow.Engines;

public partial class QualityRuleCoordinator
{
    private static readonly WorkflowEngineDescriptor FileManifestEngineDescriptor = new(
        EngineId: "file-manifest",
        DisplayName: "File Manifest Cross-Verification",
        Kind: ValidationEngineKinds.QualityRule,
        Description: "Cross-verifies embedded payload file/evidence manifests against uploaded scanned file envelopes.");

    /// <summary>
    /// Generic, schema-agnostic cross-verification between an embedded payload attachment manifest array
    /// (declared via <see cref="FileManifestBinding"/>) and the platform's scanned uploaded file envelopes
    /// (<c>ambient.files.byId</c>). Works for any schema with <c>FilePolicy.Enabled == true</c>.
    /// </summary>
    private void EvaluateFileManifestCrossVerification(
        JsonNode rootNode,
        IReadOnlyDictionary<string, JsonNode?> ambientContext,
        FileManifestBinding binding,
        BusinessRuleValidationOptions validationOptions,
        List<ValidationError> violations,
        Func<WorkflowEngineDescriptor, EngineTraceAccumulator> getOrCreateAccumulator)
    {
        var norm = binding.Normalise();
        if (!SchemaIdentifierConfig.TryParsePointerSegments(norm.ArrayPointer, out var arraySegments))
        {
            return;
        }

        if (TryNavigateJsonNode(rootNode, arraySegments) is not JsonArray manifestArray || manifestArray.Count == 0)
        {
            return;
        }

        var acc = getOrCreateAccumulator(FileManifestEngineDescriptor);
        var startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        var filesById = ExtractAmbientFilesById(ambientContext);
        var requireReadyStatus = norm.RequireReadyOnFinalise &&
                                 validationOptions.OperationKind != WorkflowOperationKind.SubmissionDraft;

        for (var i = 0; i < manifestArray.Count; i++)
        {
            if (manifestArray[i] is not JsonObject itemObj)
            {
                continue;
            }

            var fileId = itemObj[norm.FileIdProperty] is JsonValue idVal && idVal.TryGetValue<string>(out var idStr)
                ? idStr?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(fileId))
            {
                continue;
            }

            acc.RulesEvaluatedCount++;
            var idPath = $"{norm.ArrayPointer}/{i}/{norm.FileIdProperty}";

            if (!filesById.TryGetValue(fileId, out var uploadedFileObj))
            {
                var msg = $"Manifest item '{fileId}' does not match any uploaded submission file attachment.";
                _instrumentation.RuleViolation("FILE-MANIFEST-MISSING", "file-manifest", "error", idPath, msg);
                violations.Add(new ValidationError(
                    PropertyPath: idPath,
                    Message: msg,
                    RuleId: "FILE-MANIFEST-MISSING",
                    Severity: RuleSeverity.Error,
                    Action: "reject_submission",
                    EngineId: "file-manifest"));
                acc.ViolationCount++;
                continue;
            }

            var status = uploadedFileObj["status"] is JsonValue stVal && stVal.TryGetValue<string>(out var stStr)
                ? stStr?.Trim()
                : null;
            if (requireReadyStatus && !string.Equals(status, "Ready", StringComparison.OrdinalIgnoreCase))
            {
                var msg = $"Uploaded file '{fileId}' has status '{status ?? "Unknown"}' and must be 'Ready' before finalisation.";
                _instrumentation.RuleViolation("FILE-MANIFEST-NOT-READY", "file-manifest", "error", idPath, msg);
                violations.Add(new ValidationError(
                    PropertyPath: idPath,
                    Message: msg,
                    RuleId: "FILE-MANIFEST-NOT-READY",
                    Severity: RuleSeverity.Error,
                    Action: "reject_submission",
                    EngineId: "file-manifest"));
                acc.ViolationCount++;
            }

            if (!string.IsNullOrWhiteSpace(norm.CategoryProperty))
            {
                var manifestCategory = itemObj[norm.CategoryProperty] is JsonValue mCatVal && mCatVal.TryGetValue<string>(out var mCatStr)
                    ? mCatStr?.Trim()
                    : null;
                var uploadedCategory = uploadedFileObj["category"] is JsonValue uCatVal && uCatVal.TryGetValue<string>(out var uCatStr)
                    ? uCatStr?.Trim()
                    : null;

                if (!string.IsNullOrWhiteSpace(manifestCategory) &&
                    !string.IsNullOrWhiteSpace(uploadedCategory) &&
                    !string.Equals(manifestCategory, uploadedCategory, StringComparison.OrdinalIgnoreCase))
                {
                    var catPath = $"{norm.ArrayPointer}/{i}/{norm.CategoryProperty}";
                    var msg = $"Manifest item '{fileId}' {norm.CategoryProperty} '{manifestCategory}' does not match uploaded file category '{uploadedCategory}'.";
                    _instrumentation.RuleViolation("FILE-MANIFEST-CATEGORY-MISMATCH", "file-manifest", "error", catPath, msg);
                    violations.Add(new ValidationError(
                        PropertyPath: catPath,
                        Message: msg,
                        RuleId: "FILE-MANIFEST-CATEGORY-MISMATCH",
                        Severity: RuleSeverity.Error,
                        Action: "reject_submission",
                        EngineId: "file-manifest"));
                    acc.ViolationCount++;
                }
            }

            if (!string.IsNullOrWhiteSpace(norm.Sha256Property))
            {
                var manifestSha = itemObj[norm.Sha256Property] is JsonValue mShaVal && mShaVal.TryGetValue<string>(out var mShaStr)
                    ? mShaStr?.Trim()
                    : null;
                var uploadedSha = uploadedFileObj["sha256"] is JsonValue uShaVal && uShaVal.TryGetValue<string>(out var uShaStr)
                    ? uShaStr?.Trim()
                    : null;

                if (!string.IsNullOrWhiteSpace(manifestSha) &&
                    !string.IsNullOrWhiteSpace(uploadedSha) &&
                    !string.Equals(manifestSha, uploadedSha, StringComparison.OrdinalIgnoreCase))
                {
                    var shaPath = $"{norm.ArrayPointer}/{i}/{norm.Sha256Property}";
                    var msg = $"Manifest item '{fileId}' {norm.Sha256Property} does not match the scanned uploaded file SHA-256.";
                    _instrumentation.RuleViolation("FILE-MANIFEST-CHECKSUM-MISMATCH", "file-manifest", "error", shaPath, msg);
                    violations.Add(new ValidationError(
                        PropertyPath: shaPath,
                        Message: msg,
                        RuleId: "FILE-MANIFEST-CHECKSUM-MISMATCH",
                        Severity: RuleSeverity.Error,
                        Action: "reject_submission",
                        EngineId: "file-manifest"));
                    acc.ViolationCount++;
                }
            }
        }

        acc.ElapsedTicks += System.Diagnostics.Stopwatch.GetTimestamp() - startTicks;
    }

    private static JsonNode? TryNavigateJsonNode(JsonNode root, IReadOnlyList<string> segments)
    {
        JsonNode? current = root;
        foreach (var seg in segments)
        {
            if (current is JsonObject obj && obj.TryGetPropertyValue(seg, out var next))
            {
                current = next;
            }
            else
            {
                return null;
            }
        }

        return current;
    }

    private static Dictionary<string, JsonObject> ExtractAmbientFilesById(
        IReadOnlyDictionary<string, JsonNode?> ambientContext)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);

        JsonObject? filesObj = null;
        if (ambientContext.TryGetValue("ambient", out var ambientNode) &&
            ambientNode is JsonObject ambObj &&
            ambObj.TryGetPropertyValue("files", out var nestedFiles) &&
            nestedFiles is JsonObject nestedFilesObj)
        {
            filesObj = nestedFilesObj;
        }
        else if (ambientContext.TryGetValue("files", out var topFiles) && topFiles is JsonObject topFilesObj)
        {
            filesObj = topFilesObj;
        }

        if (filesObj is null)
        {
            return result;
        }

        if (filesObj.TryGetPropertyValue("byId", out var byIdNode) && byIdNode is JsonObject byIdObj)
        {
            foreach (var (key, val) in byIdObj)
            {
                if (val is JsonObject fileObj)
                {
                    result[key] = fileObj;
                }
            }
        }

        if (result.Count == 0 && filesObj.TryGetPropertyValue("items", out var itemsNode) && itemsNode is JsonArray itemsArr)
        {
            foreach (var itemObj in itemsArr.OfType<JsonObject>())
            {
                if (itemObj["fileId"] is JsonValue idVal && idVal.TryGetValue<string>(out var fid) && !string.IsNullOrWhiteSpace(fid))
                {
                    result.TryAdd(fid, itemObj);
                }
            }
        }

        return result;
    }
}
