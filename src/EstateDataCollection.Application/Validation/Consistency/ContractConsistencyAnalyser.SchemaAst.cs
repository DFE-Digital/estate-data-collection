using System.Text.Json.Nodes;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Validation.Consistency;

public sealed partial class ContractConsistencyAnalyser
{
    private static SchemaAstNode? TryBuildSchemaAst(string rawSchemaJson)
    {
        try
        {
            if (JsonNode.Parse(rawSchemaJson) is not JsonObject rootObj)
            {
                return null;
            }

            return BuildNode(rootObj, rootObj, canonicalPath: string.Empty, isRequired: false, depth: 0, []);
        }
        catch
        {
            return null;
        }
    }

    private static SchemaAstNode BuildNode(
        JsonObject schemaObj,
        JsonObject rootSchema,
        string canonicalPath,
        bool isRequired,
        int depth,
        HashSet<string> visitedRefs)
    {
        var merged = ResolveEffectiveSchemaObjects(schemaObj, rootSchema, visitedRefs);
        var requiredSet = new HashSet<string>(StringComparer.Ordinal);
        var enumValues = new List<string>();
        double? minNum = null;
        double? maxNum = null;
        var isObjectType = false;
        var isClosedAdditionalProperties = false;

        foreach (var obj in merged)
        {
            if (obj.TryGetPropertyValue("type", out var typeNode))
            {
                if (typeNode is JsonValue tv && tv.TryGetValue<string>(out var typeStr) &&
                    string.Equals(typeStr, "object", StringComparison.OrdinalIgnoreCase))
                {
                    isObjectType = true;
                }
                else if (typeNode is JsonArray typeArr && typeArr.Any(t =>
                    t is JsonValue itemVal && itemVal.TryGetValue<string>(out var itemType) &&
                    string.Equals(itemType, "object", StringComparison.OrdinalIgnoreCase)))
                {
                    isObjectType = true;
                }
            }

            if (obj.TryGetPropertyValue("additionalProperties", out var apNode) &&
                apNode is JsonValue apVal &&
                apVal.TryGetValue<bool>(out var allowAdditional) &&
                !allowAdditional)
            {
                isClosedAdditionalProperties = true;
            }

            if (obj.TryGetPropertyValue("required", out var reqNode) && reqNode is JsonArray reqArr)
            {
                foreach (var item in reqArr)
                {
                    if (item is JsonValue v && v.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name))
                    {
                        requiredSet.Add(name);
                    }
                }
            }

            if (obj.TryGetPropertyValue("enum", out var enumNode) && enumNode is JsonArray enumArr)
            {
                foreach (var item in enumArr)
                {
                    if (item is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        enumValues.Add(s);
                    }
                }
            }
            else if (obj.TryGetPropertyValue("const", out var constNode) && constNode is JsonValue cv && cv.TryGetValue<string>(out var cs))
            {
                enumValues.Add(cs);
            }

            if (obj.TryGetPropertyValue("minimum", out var minNode) && TryGetNumericLiteral(minNode, out var mn))
            {
                minNum = mn;
            }

            if (obj.TryGetPropertyValue("maximum", out var maxNode) && TryGetNumericLiteral(maxNode, out var mx))
            {
                maxNum = mx;
            }
        }

        var properties = new Dictionary<string, SchemaAstNode>(StringComparer.Ordinal);
        SchemaAstNode? itemsNode = null;
        var hasExplicitProperties = false;

        if (depth < MaxAstDepth)
        {
            foreach (var obj in merged)
            {
                if (obj.TryGetPropertyValue("properties", out var propsNode) && propsNode is JsonObject propsObj)
                {
                    isObjectType = true;
                    if (propsObj.Count > 0)
                    {
                        hasExplicitProperties = true;
                    }

                    foreach (var (propName, propVal) in propsObj)
                    {
                        if (propVal is JsonObject propSchemaObj && !properties.ContainsKey(propName))
                        {
                            var childPath = string.IsNullOrEmpty(canonicalPath) ? propName : $"{canonicalPath}.{propName}";
                            properties[propName] = BuildNode(
                                propSchemaObj,
                                rootSchema,
                                childPath,
                                requiredSet.Contains(propName),
                                depth + 1,
                                new HashSet<string>(visitedRefs, StringComparer.OrdinalIgnoreCase));
                        }
                    }
                }

                if (itemsNode is null && obj.TryGetPropertyValue("items", out var itemsVal) && itemsVal is JsonObject itemsObj)
                {
                    var itemPath = string.IsNullOrEmpty(canonicalPath) ? "[]" : $"{canonicalPath}[]";
                    itemsNode = BuildNode(
                        itemsObj,
                        rootSchema,
                        itemPath,
                        isRequired: false,
                        depth + 1,
                        new HashSet<string>(visitedRefs, StringComparer.OrdinalIgnoreCase));
                }
            }
        }

        // Synthesize AST nodes for fields listed in "required" even when "properties" is omitted or empty ({})
        foreach (var reqName in requiredSet)
        {
            if (!properties.ContainsKey(reqName))
            {
                var childPath = string.IsNullOrEmpty(canonicalPath) ? reqName : $"{canonicalPath}.{reqName}";
                properties[reqName] = new SchemaAstNode(
                    CanonicalPath: childPath,
                    Properties: new Dictionary<string, SchemaAstNode>(StringComparer.Ordinal),
                    HasExplicitProperties: false,
                    IsObjectType: false,
                    Items: null,
                    IsRequiredInParent: true,
                    EnumValues: null,
                    Minimum: null,
                    Maximum: null);
            }
        }

        // An empty "properties": {} is only a closed schema when "additionalProperties": false is explicitly set
        if (isClosedAdditionalProperties)
        {
            hasExplicitProperties = true;
        }

        return new SchemaAstNode(
            CanonicalPath: canonicalPath,
            Properties: properties,
            HasExplicitProperties: hasExplicitProperties,
            IsObjectType: isObjectType,
            Items: itemsNode,
            IsRequiredInParent: isRequired,
            EnumValues: enumValues.Count > 0 ? enumValues.Distinct(StringComparer.Ordinal).ToList() : null,
            Minimum: minNum,
            Maximum: maxNum);
    }

    private static List<JsonObject> ResolveEffectiveSchemaObjects(
        JsonObject schemaObj,
        JsonObject rootSchema,
        HashSet<string> visitedRefs)
    {
        var list = new List<JsonObject> { schemaObj };

        if (schemaObj.TryGetPropertyValue("$ref", out var refNode) &&
            refNode is JsonValue refVal &&
            refVal.TryGetValue<string>(out var refPointer) &&
            !string.IsNullOrWhiteSpace(refPointer) &&
            visitedRefs.Add(refPointer))
        {
            var resolved = ResolveLocalPointer(rootSchema, refPointer);
            if (resolved is not null)
            {
                list.AddRange(ResolveEffectiveSchemaObjects(resolved, rootSchema, visitedRefs));
            }
        }

        foreach (var combinator in new[] { "allOf", "anyOf", "oneOf" })
        {
            if (schemaObj.TryGetPropertyValue(combinator, out var combNode) && combNode is JsonArray combArr)
            {
                foreach (var branch in combArr)
                {
                    if (branch is JsonObject branchObj)
                    {
                        list.AddRange(ResolveEffectiveSchemaObjects(branchObj, rootSchema, visitedRefs));
                    }
                }
            }
        }

        return list;
    }

    private static JsonObject? ResolveLocalPointer(JsonObject root, string pointer)
    {
        if (!pointer.StartsWith("#/", StringComparison.Ordinal))
        {
            return null;
        }

        var parts = pointer[2..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        JsonNode? current = root;
        foreach (var rawPart in parts)
        {
            var unescaped = rawPart.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (current is JsonObject obj && obj.TryGetPropertyValue(unescaped, out var next))
            {
                current = next;
            }
            else
            {
                return null;
            }
        }

        return current as JsonObject;
    }

    /// <summary>
    /// Mirrors <c>RuleTargetResolver</c>'s runtime evaluation context:
    /// - Array-element targets (<c>...[]</c>) evaluate on the array item itself.
    /// - Non-array leaf targets evaluate on the parent object, and if the target leaf is itself an object schema,
    ///   its properties are merged into the evaluation context alongside the parent object's properties.
    /// - <c>$parent</c> is always anchored to the target path (for non-array leaves, <c>$parent</c> is the parent object).
    /// </summary>
    private static EvaluationScope ResolveEvaluationScope(string normalizedTargetPath, SchemaAstNode? targetAst)
    {
        if (IsRootPath(normalizedTargetPath))
        {
            return new EvaluationScope(string.Empty, null, string.Empty);
        }

        var segments = SplitSegments(normalizedTargetPath);
        if (segments.Length == 0)
        {
            return new EvaluationScope(string.Empty, null, string.Empty);
        }

        var lastSegment = segments[^1];
        if (lastSegment.EndsWith("[]", StringComparison.Ordinal))
        {
            return new EvaluationScope(normalizedTargetPath, null, normalizedTargetPath);
        }

        var parentPath = segments.Length > 1
            ? string.Join('.', segments[..^1])
            : string.Empty;

        var isObjectLeaf = targetAst is not null &&
                           targetAst.Items is null &&
                           (targetAst.HasExplicitProperties || targetAst.IsObjectType);

        return new EvaluationScope(
            ContextPath: parentPath,
            MergedChildPath: isObjectLeaf ? normalizedTargetPath : null,
            AncestorBasePath: normalizedTargetPath);
    }

    private static AstLookupResult ResolveExpressionReference(
        SchemaAstNode rootAst,
        EvaluationScope scope,
        string exprPath,
        bool allowRootFallback)
    {
        var normalizedExpr = NormaliseRulePath(exprPath);

        if (string.Equals(normalizedExpr, "$root", StringComparison.Ordinal) ||
            normalizedExpr.StartsWith("$root.", StringComparison.Ordinal))
        {
            return ResolvePathInAst(rootAst, ExpandRelativeScope(string.Empty, normalizedExpr));
        }

        if (string.Equals(normalizedExpr, "$parent", StringComparison.Ordinal) ||
            normalizedExpr.StartsWith("$parent.", StringComparison.Ordinal) ||
            string.Equals(normalizedExpr, "__edc_parent", StringComparison.Ordinal) ||
            normalizedExpr.StartsWith("__edc_parent.", StringComparison.Ordinal))
        {
            var ancestorExpanded = ExpandRelativeScope(scope.AncestorBasePath, normalizedExpr);
            return ResolvePathInAst(rootAst, ancestorExpanded);
        }

        AstLookupResult? openObjectFallback = null;
        AstLookupResult? caseMismatchFallback = null;
        AstLookupResult? missingFallback = null;

        void ConsiderCandidate(AstLookupResult result)
        {
            if (result.Status == AstLookupStatus.OpenObject && openObjectFallback is null)
            {
                openObjectFallback = result;
            }
            else if (result.Status == AstLookupStatus.CaseMismatch && caseMismatchFallback is null)
            {
                caseMismatchFallback = result;
            }
            else if (result.Status == AstLookupStatus.Missing)
            {
                if (missingFallback is null || (missingFallback.SuggestedPath is null && result.SuggestedPath is not null))
                {
                    missingFallback = result;
                }
            }
        }

        // 1. Check merged child object properties first (when targeting a non-array object leaf, e.g. "replacement")
        if (!string.IsNullOrWhiteSpace(scope.MergedChildPath))
        {
            var mergedLookup = ResolvePathInAst(rootAst, ExpandRelativeScope(scope.MergedChildPath, normalizedExpr));
            if (mergedLookup.Status == AstLookupStatus.Found)
            {
                return mergedLookup;
            }

            ConsiderCandidate(mergedLookup);
        }

        // 2. Check primary context object (array element for "...[]", or parent object for non-array leaf)
        var primaryLookup = ResolvePathInAst(rootAst, ExpandRelativeScope(scope.ContextPath, normalizedExpr));
        if (primaryLookup.Status == AstLookupStatus.Found)
        {
            return primaryLookup;
        }

        ConsiderCandidate(primaryLookup);

        // 3. Root fallback (RuleTargetResolver attaches root top-level properties to enriched contexts)
        if (allowRootFallback && !IsRootPath(scope.ContextPath))
        {
            var fromRoot = ResolvePathInAst(rootAst, normalizedExpr);
            if (fromRoot.Status == AstLookupStatus.Found)
            {
                return fromRoot;
            }

            if (fromRoot.Status == AstLookupStatus.OpenObject)
            {
                ConsiderCandidate(fromRoot);
            }
        }

        return openObjectFallback ?? caseMismatchFallback ?? missingFallback ?? primaryLookup;
    }

    private static string ResolveScopedCollectionPath(
        SchemaAstNode? rootAst,
        EvaluationScope scope,
        string collectionExpr)
    {
        if (rootAst is not null)
        {
            var allowRootFallback = !collectionExpr.StartsWith("$parent", StringComparison.Ordinal) &&
                                    !collectionExpr.StartsWith("$root", StringComparison.Ordinal) &&
                                    !collectionExpr.StartsWith("__edc_parent", StringComparison.Ordinal);
            var lookup = ResolveExpressionReference(rootAst, scope, collectionExpr, allowRootFallback);
            if (lookup.Status == AstLookupStatus.Found && !string.IsNullOrWhiteSpace(lookup.CanonicalPath))
            {
                return lookup.CanonicalPath;
            }
        }

        var baseScope = collectionExpr.StartsWith("$parent", StringComparison.Ordinal) ||
                        collectionExpr.StartsWith("__edc_parent", StringComparison.Ordinal)
            ? scope.AncestorBasePath
            : scope.ContextPath;
        return ExpandRelativeScope(baseScope, collectionExpr);
    }

    private static string ExpandRelativeScope(string currentScope, string exprPath)
    {
        var normalizedExpr = NormaliseRulePath(exprPath);
        if (normalizedExpr.StartsWith("$root.", StringComparison.Ordinal))
        {
            return normalizedExpr["$root.".Length..];
        }

        if (string.Equals(normalizedExpr, "$root", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        var scopeSegments = SplitSegments(currentScope).ToList();
        var exprSegments = SplitSegments(normalizedExpr).ToList();

        while (exprSegments.Count > 0 && exprSegments[0] is "$parent" or "__edc_parent")
        {
            exprSegments.RemoveAt(0);
            if (scopeSegments.Count > 0)
            {
                scopeSegments.RemoveAt(scopeSegments.Count - 1);
            }
        }

        scopeSegments.AddRange(exprSegments);
        return string.Join('.', scopeSegments);
    }

    private static string CanonicalizeFieldKey(SchemaAstNode? rootAst, EvaluationScope scope, string fieldExpr)
    {
        if (rootAst is not null)
        {
            var res = ResolveExpressionReference(rootAst, scope, fieldExpr, allowRootFallback: true);
            if (res.Status == AstLookupStatus.Found && !string.IsNullOrWhiteSpace(res.CanonicalPath))
            {
                return res.CanonicalPath.Replace("[]", string.Empty, StringComparison.Ordinal);
            }
        }

        var expanded = ExpandRelativeScope(scope.ContextPath, fieldExpr);
        return expanded.Replace("[]", string.Empty, StringComparison.Ordinal);
    }

    private static AstLookupResult ResolvePathInAst(SchemaAstNode rootAst, string rawPath)
    {
        var normalized = NormaliseRulePath(rawPath);
        if (IsRootPath(normalized))
        {
            return new AstLookupResult(AstLookupStatus.Found, rootAst, rootAst.CanonicalPath, null);
        }

        var segments = SplitSegments(normalized);
        var current = rootAst;
        var canonicalMatched = new List<string>();

        for (var i = 0; i < segments.Length; i++)
        {
            var rawSeg = segments[i];
            var hadArraySuffix = rawSeg.EndsWith("[]", StringComparison.Ordinal);
            var segName = hadArraySuffix ? rawSeg[..^2] : StripBracketIndex(rawSeg);
            var hadIndexSuffix = rawSeg.Length != segName.Length;

            if (string.IsNullOrEmpty(segName) && current.Items is not null)
            {
                current = current.Items;
                continue;
            }

            if (current.Properties.TryGetValue(segName, out var exactChild))
            {
                canonicalMatched.Add(exactChild.Items is not null && hadIndexSuffix ? $"{segName}[]" : segName);
                current = (hadIndexSuffix || (i + 1 < segments.Length && exactChild.Items is not null)) && exactChild.Items is not null
                    ? exactChild.Items
                    : exactChild;
                continue;
            }

            if (!current.HasExplicitProperties)
            {
                // Open object / untyped schema node — cannot prove field missing
                return new AstLookupResult(AstLookupStatus.OpenObject, null, null, null);
            }

            // Case-insensitive exact match
            var caseMatch = current.Properties.Keys.FirstOrDefault(k => string.Equals(k, segName, StringComparison.OrdinalIgnoreCase));
            if (caseMatch is not null)
            {
                canonicalMatched.Add(caseMatch);
                return new AstLookupResult(
                    AstLookupStatus.CaseMismatch,
                    null,
                    null,
                    string.Join('.', canonicalMatched));
            }

            // Fuzzy suggestion (Levenshtein distance <= 2 or 3)
            var fuzzy = FindClosestPropertyName(segName, current.Properties.Keys);
            string? suggestedFull = null;
            if (fuzzy is not null)
            {
                canonicalMatched.Add(fuzzy);
                suggestedFull = string.Join('.', canonicalMatched);
            }

            return new AstLookupResult(AstLookupStatus.Missing, null, null, suggestedFull);
        }

        return new AstLookupResult(AstLookupStatus.Found, current, current.CanonicalPath, null);
    }

    private static void ReportReferenceFinding(
        string ruleId,
        string exprToken,
        string lookupExpr,
        EvaluationScope scope,
        string? originalRulePath,
        SchemaAstNode rootAst,
        AstLookupResult lookup,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        if (lookup.Status is AstLookupStatus.Found or AstLookupStatus.OpenObject)
        {
            return;
        }

        var scopeDescription = DescribeEvaluationScope(scope, lookupExpr, originalRulePath);
        var metadata = new Dictionary<string, object?>
        {
            ["scope"] = string.IsNullOrWhiteSpace(scope.ContextPath) ? "/" : scope.ContextPath,
            ["suggestion"] = lookup.SuggestedPath
        };

        if (!string.IsNullOrWhiteSpace(originalRulePath))
        {
            metadata["rulePath"] = originalRulePath;
        }

        if (lookup.Status == AstLookupStatus.CaseMismatch)
        {
            metadata["check"] = "field_casing";
            addFinding(
                RuleSeverity.Error,
                ToJsonPointer(exprToken),
                ConsistencyAnalyserMessages.FieldCasingMismatch(ruleId, exprToken, scopeDescription, lookup.SuggestedPath),
                ruleId,
                metadata);
        }
        else if (lookup.Status == AstLookupStatus.Missing)
        {
            metadata["check"] = "missing_field";
            IReadOnlyList<string>? foundElsewhere = null;
            if (lookup.SuggestedPath is null)
            {
                var matches = FindFieldLocationsInAst(rootAst, lookupExpr, maxMatches: 3);
                if (matches.Count > 0)
                {
                    foundElsewhere = matches;
                    metadata["foundElsewhere"] = matches.ToArray();
                }
            }

            addFinding(
                RuleSeverity.Error,
                ToJsonPointer(exprToken),
                ConsistencyAnalyserMessages.FieldMissingInSchema(ruleId, exprToken, scopeDescription, lookup.SuggestedPath, foundElsewhere),
                ruleId,
                metadata);
        }
    }

    private static string DescribeEvaluationScope(EvaluationScope scope, string lookupExpr, string? originalRulePath)
    {
        var normalizedExpr = NormaliseRulePath(lookupExpr);
        if (string.Equals(normalizedExpr, "$root", StringComparison.Ordinal) ||
            normalizedExpr.StartsWith("$root.", StringComparison.Ordinal))
        {
            return "root scope '/'";
        }

        if (normalizedExpr.StartsWith("$parent.", StringComparison.Ordinal) ||
            normalizedExpr.StartsWith("__edc_parent.", StringComparison.Ordinal))
        {
            var ancestorBase = string.IsNullOrWhiteSpace(scope.AncestorBasePath) ? "/" : scope.AncestorBasePath;
            return $"ancestor of '{ancestorBase}'";
        }

        var contextDisplay = string.IsNullOrWhiteSpace(scope.ContextPath)
            ? "root scope '/'"
            : $"scope '{scope.ContextPath}'";

        if (!string.IsNullOrWhiteSpace(scope.MergedChildPath))
        {
            contextDisplay = string.IsNullOrWhiteSpace(scope.ContextPath)
                ? $"scope '{scope.MergedChildPath}' (or root '/')"
                : $"scope '{scope.MergedChildPath}' (or parent '{scope.ContextPath}')";
        }

        if (!string.IsNullOrWhiteSpace(originalRulePath) &&
            !string.Equals(originalRulePath, scope.ContextPath, StringComparison.Ordinal) &&
            !string.Equals(originalRulePath, scope.MergedChildPath, StringComparison.Ordinal))
        {
            return $"{contextDisplay} for rule path '{originalRulePath}'";
        }

        return contextDisplay;
    }

    private static List<string> FindFieldLocationsInAst(SchemaAstNode rootAst, string lookupExpr, int maxMatches)
    {
        var normalized = NormaliseRulePath(lookupExpr);
        var parts = SplitSegments(normalized)
            .Where(s => s is not ("$parent" or "__edc_parent" or "$root" or "root" or "__edc_root"))
            .Select(StripBracketIndex)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();

        if (parts.Length == 0)
        {
            return [];
        }

        var searchSuffix = string.Join('.', parts);
        var dottedSuffix = "." + searchSuffix;
        var results = new List<string>();
        var queue = new Queue<SchemaAstNode>();
        queue.Enqueue(rootAst);

        while (queue.Count > 0 && results.Count < maxMatches)
        {
            var node = queue.Dequeue();
            if (!string.IsNullOrWhiteSpace(node.CanonicalPath))
            {
                var comparablePath = node.CanonicalPath.Replace("[]", string.Empty, StringComparison.Ordinal);
                if (string.Equals(comparablePath, searchSuffix, StringComparison.Ordinal) ||
                    comparablePath.EndsWith(dottedSuffix, StringComparison.Ordinal))
                {
                    if (!results.Contains(node.CanonicalPath, StringComparer.Ordinal))
                    {
                        results.Add(node.CanonicalPath);
                    }
                }
            }

            foreach (var child in node.Properties.Values)
            {
                queue.Enqueue(child);
            }

            if (node.Items is not null)
            {
                queue.Enqueue(node.Items);
            }
        }

        return results;
    }

    private static string? FindClosestPropertyName(string candidate, IEnumerable<string> options)
    {
        string? best = null;
        var bestDist = int.MaxValue;
        var maxAllowed = candidate.Length <= 4 ? 1 : 3;

        foreach (var opt in options)
        {
            var dist = LevenshteinDistance(candidate.ToLowerInvariant(), opt.ToLowerInvariant());
            if (dist <= maxAllowed && dist < bestDist)
            {
                bestDist = dist;
                best = opt;
            }
        }

        return best;
    }

    private static int LevenshteinDistance(string a, string b)
    {
        var dp = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) dp[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) dp[0, j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                dp[i, j] = Math.Min(
                    Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1),
                    dp[i - 1, j - 1] + cost);
            }
        }

        return dp[a.Length, b.Length];
    }
}
