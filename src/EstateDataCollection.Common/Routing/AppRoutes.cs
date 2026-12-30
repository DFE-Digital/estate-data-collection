using EstateDataCollection.Common.Extensions;

namespace EstateDataCollection.Common.Routing;

/// <summary>
/// Central route templates and URL builders shared across Azure Functions triggers.
/// Changing a prefix or route constant here updates endpoint wiring and generated links everywhere.
/// </summary>
/// <remarks>
/// Typically within a ASP.net application a Url or UrlHelper method would be used for building a URL from a page or
/// controller endpoint, we don't have that within a Functions world so require a central location to help manage routing.
/// </remarks>
public static class AppRoutes
{
    public static class AdminUi
    {
        public const string Prefix = "manage";
        public const string Root = $"/{Prefix}";

        public static class Templates
        {
            public const string Dashboard = Prefix;
            public const string Health = $"{Prefix}/health";
            public const string SignedOut = $"{Prefix}/signed-out";
            public const string Statistics = $"{Prefix}/statistics";
            public const string Submissions = $"{Prefix}/submissions";
            public const string Workflows = $"{Prefix}/workflows";
            public const string WorkflowBookmarks = $"{Prefix}/workflow/bookmarks";
            public const string WorkflowBookmarkDetail = $"{Prefix}/workflow/bookmarks/{{pipelineName}}/{{correlationKey}}";
            public const string Alerts = $"{Prefix}/alerts";
            public const string AlertOrganisationDetail = $"{Prefix}/alerts/{{orgKey}}";
            public const string SubmissionDetail = $"{Prefix}/submissions/{{submissionId:guid}}";
            public const string Workbench = $"{Prefix}/workbench";
            public const string WorkbenchVerify = $"{Prefix}/workbench/verify";
            public const string WorkbenchSubmit = $"{Prefix}/workbench/submit";
            public const string RunAllTests = $"{Prefix}/tests/run";
            public const string SchemaVersions = $"{Prefix}/contracts/{{schemaName}}";
            public const string SchemaDetail = $"{Prefix}/contracts/{{schemaName}}/{{version:int}}/details";
            public const string SchemaTests = $"{Prefix}/contracts/{{schemaName}}/{{version:int}}/tests";
            public const string SchemaTestsRun = $"{Prefix}/contracts/{{schemaName}}/{{version:int}}/tests/run";
            public const string SchemaSchedule = $"{Prefix}/contracts/{{schemaName}}/{{version:int}}/schedule";
            public const string SchemaSignOff = $"{Prefix}/contracts/{{schemaName}}/{{version:int}}/signoff";
            public const string SchemaDelete = $"{Prefix}/contracts/{{schemaName}}/{{version:int}}/delete";
        }

        public const string Dashboard = $"/{Templates.Dashboard}";
        public const string Health = $"/{Templates.Health}";
        public const string SignedOut = $"/{Templates.SignedOut}";
        public const string Statistics = $"/{Templates.Statistics}";
        public const string Submissions = $"/{Templates.Submissions}";
        public const string Workflows = $"/{Templates.Workflows}";
        public const string WorkflowBookmarks = $"/{Templates.WorkflowBookmarks}";
        public const string Alerts = $"/{Templates.Alerts}";
        public const string Workbench = $"/{Templates.Workbench}";
        public const string WorkbenchVerify = $"/{Templates.WorkbenchVerify}";
        public const string WorkbenchSubmit = $"/{Templates.WorkbenchSubmit}";
        public const string RunAllTests = $"/{Templates.RunAllTests}";

        public static string SubmissionsFiltered(
            string? schemaName = null,
            int? version = null,
            string? status = null,
            string? query = null,
            string? orgKey = null)
        {
            var parameters = new List<string>();
            if (!string.IsNullOrWhiteSpace(schemaName))
            {
                parameters.Add($"schemaName={Uri.EscapeDataString(schemaName)}");
            }

            if (version.HasValue)
            {
                parameters.Add($"version={version.Value}");
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                parameters.Add($"status={Uri.EscapeDataString(status)}");
            }

            if (!string.IsNullOrWhiteSpace(query))
            {
                parameters.Add($"q={Uri.EscapeDataString(query)}");
            }

            if (!string.IsNullOrWhiteSpace(orgKey))
            {
                parameters.Add($"orgKey={Uri.EscapeDataString(orgKey)}");
            }

            return parameters.Count == 0
                ? Submissions
                : $"{Submissions}?{string.Join("&", parameters)}";
        }

        public static string AlertsFiltered(
            string? orgKey = null,
            string? query = null)
        {
            var parameters = new List<string>();
            if (!string.IsNullOrWhiteSpace(orgKey))
            {
                parameters.Add($"orgKey={Uri.EscapeDataString(orgKey)}");
            }

            if (!string.IsNullOrWhiteSpace(query))
            {
                parameters.Add($"q={Uri.EscapeDataString(query)}");
            }

            return parameters.Count == 0
                ? Alerts
                : $"{Alerts}?{string.Join("&", parameters)}";
        }

        public static string AlertOrganisationDetail(string orgKey, string? query = null)
        {
            var basePath = $"/{Templates.AlertOrganisationDetail}".FormatWith(new
            {
                orgKey = Uri.EscapeDataString(orgKey)
            });

            return string.IsNullOrWhiteSpace(query)
                ? basePath
                : $"{basePath}?q={Uri.EscapeDataString(query)}";
        }

        public static string WorkflowBookmarksFiltered(
            string? pipelineName = null,
            string? status = null,
            bool overdueOnly = false,
            string? query = null)
        {
            var parameters = new List<string>();
            if (!string.IsNullOrWhiteSpace(pipelineName))
            {
                parameters.Add($"pipelineName={Uri.EscapeDataString(pipelineName)}");
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                parameters.Add($"status={Uri.EscapeDataString(status)}");
            }

            if (overdueOnly)
            {
                parameters.Add("overdueOnly=true");
            }

            if (!string.IsNullOrWhiteSpace(query))
            {
                parameters.Add($"q={Uri.EscapeDataString(query)}");
            }

            return parameters.Count == 0
                ? WorkflowBookmarks
                : $"{WorkflowBookmarks}?{string.Join("&", parameters)}";
        }

        public static string WorkflowBookmarkDetail(string pipelineName, string correlationKey)
        {
            return $"/{Templates.WorkflowBookmarkDetail}".FormatWith(new
            {
                pipelineName = Uri.EscapeDataString(pipelineName),
                correlationKey = Uri.EscapeDataString(correlationKey)
            });
        }

        public static string SubmissionDetail(Guid submissionId)
        {
            return $"/{Templates.SubmissionDetail}".FormatWith(new { submissionId });
        }

        public static string SubmissionDetailFiles(Guid submissionId)
        {
            return $"{SubmissionDetail(submissionId)}#submission-files";
        }

        public static string SchemaVersions(string schemaName)
        {
            return $"/{Templates.SchemaVersions}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName)
            });
        }

        public static string SchemaDetail(string schemaName, int version, string? notice = null)
        {
            var basePath = $"/{Templates.SchemaDetail}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
            return string.IsNullOrWhiteSpace(notice)
                ? basePath
                : $"{basePath}?notice={Uri.EscapeDataString(notice)}";
        }

        public static string SchemaTests(string schemaName, int version, string? notice = null)
        {
            var basePath = $"/{Templates.SchemaTests}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
            return string.IsNullOrWhiteSpace(notice)
                ? basePath
                : $"{basePath}?notice={Uri.EscapeDataString(notice)}";
        }

        public static string SchemaTestsRun(string schemaName, int version)
        {
            return $"/{Templates.SchemaTestsRun}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }

        public static string SchemaSchedule(string schemaName, int version)
        {
            return $"/{Templates.SchemaSchedule}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }

        public static string SchemaSignOff(string schemaName, int version)
        {
            return $"/{Templates.SchemaSignOff}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }

        public static string SchemaDelete(string schemaName, int version)
        {
            return $"/{Templates.SchemaDelete}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }
    }

    public static class Assets
    {
        public const string Prefix = "assets";
        public const string Root = $"/{Prefix}";

        public static class Templates
        {
            public const string Asset = $"{Prefix}/{{*assetPath}}";
            public const string FaviconIco = "images/favicon.ico";
            public const string FaviconSvg = "images/favicon.svg";
            public const string GovUkCss = "css/govuk-frontend.min.css";
            public const string DfeBrandingCss = "css/dfe-branding.css";
            public const string GovUkJs = "js/govuk-frontend.min.js";
            public const string WorkbenchJs = "js/workbench.js";
        }

        public static string Path(string assetPath)
        {
            var cleanPath = assetPath.TrimStart('/');
            return $"/{Templates.Asset}".FormatWith(new { assetPath = cleanPath });
        }

        public static string FaviconIco => Path(Templates.FaviconIco);
        public static string FaviconSvg => Path(Templates.FaviconSvg);
        public static string GovUkCss => Path(Templates.GovUkCss);
        public static string DfeBrandingCss => Path(Templates.DfeBrandingCss);
        public static string GovUkJs => Path(Templates.GovUkJs);
        public static string WorkbenchJs => Path(Templates.WorkbenchJs);
    }

    public static class AdminApi
    {
        public const string Prefix = "api";
        public const string Root = $"/{Prefix}";

        public static class Templates
        {
            public const string Schemas = $"{Prefix}/contracts";
            public const string ValidationEngines = $"{Prefix}/contracts/engines";
            public const string Workflows = $"{Prefix}/workflows";
            public const string VerifySchema = $"{Prefix}/contracts/verify";
            public const string RunSchemaTests = $"{Prefix}/contracts/tests/run";
            public const string SchemaVersionDetail = $"{Prefix}/contracts/{{schemaName}}/versions/{{version:int}}";
            public const string SubmitSchema = $"{Prefix}/contracts/{{schemaName}}/versions/{{version:int}}";
            public const string DeleteSchemaVersion = $"{Prefix}/contracts/{{schemaName}}/versions/{{version:int}}";
            public const string ScheduleSchema = $"{Prefix}/contracts/{{schemaName}}/versions/{{version:int}}/schedule";
            public const string SignOffSchema = $"{Prefix}/contracts/{{schemaName}}/versions/{{version:int}}/signoff";
            public const string UpdateSchemaTests = $"{Prefix}/contracts/{{schemaName}}/versions/{{version:int}}/tests";
            public const string CleanupExpiredFileUploads = $"{Prefix}/files/cleanup-expired";
            public const string ProcessWorkflowOutbox = $"{Prefix}/workflows/outbox/process";
        }

        public const string Schemas = $"/{Templates.Schemas}";
        public const string ValidationEngines = $"/{Templates.ValidationEngines}";
        public const string Workflows = $"/{Templates.Workflows}";
        public const string VerifySchema = $"/{Templates.VerifySchema}";
        public const string RunSchemaTests = $"/{Templates.RunSchemaTests}";
        public const string CleanupExpiredFileUploads = $"/{Templates.CleanupExpiredFileUploads}";
        public const string ProcessWorkflowOutbox = $"/{Templates.ProcessWorkflowOutbox}";

        public static string SchemaVersionDetail(string schemaName, int version)
        {
            return $"/{Templates.SchemaVersionDetail}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }

        public static string ScheduleSchema(string schemaName, int version)
        {
            return $"/{Templates.ScheduleSchema}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }

        public static string SignOffSchema(string schemaName, int version)
        {
            return $"/{Templates.SignOffSchema}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }

        public static string DeleteSchemaVersion(string schemaName, int version)
        {
            return $"/{Templates.DeleteSchemaVersion}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }

        public static string UpdateSchemaTests(string schemaName, int version)
        {
            return $"/{Templates.UpdateSchemaTests}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }
    }

    public static class PublicApi
    {
        /// <summary>
        /// Public Azure Functions host uses the default Azure Functions "api" route prefix.
        /// Trigger templates are relative to that prefix, while full URLs include "/{Prefix}".
        /// </summary>
        public const string Prefix = "api";
        public const string Root = $"/{Prefix}";

        public static class Templates
        {
            public const string About = "about";
            public const string Health = "health";
            public const string OpenApiJson = "openapi/{documentName}.json";
            public const string OpenApiYaml = "openapi/{documentName}.yaml";
            public const string ScalarDocs = "scalar/{*path}";
            public const string Schemas = "contracts";
            public const string SchemaByName = "contracts/{schemaName}";
            public const string SchemaVersionDetail = "contracts/{schemaName}/versions/{version:int}";
            public const string CreateSubmission = "submissions/{schemaName}";
            public const string SubmissionStatus = "submissions/{submissionId:guid}";
            public const string UpdateSubmission = "submissions/{submissionId:guid}";
            public const string CheckSubmission = "submissions/{submissionId:guid}/check";
            public const string FinaliseSubmission = "submissions/{submissionId:guid}/finalise";
            public const string SubmissionFiles = "submissions/{submissionId:guid}/files";
            public const string SubmissionFileDetail = "submissions/{submissionId:guid}/files/{fileId:guid}";
            public const string SubmissionFileContent = "submissions/{submissionId:guid}/files/{fileId:guid}/content";
        }

        public const string About = $"{Root}/{Templates.About}";
        public const string Health = $"{Root}/{Templates.Health}";
        public const string ScalarDocs = $"{Root}/scalar";
        public const string Schemas = $"{Root}/{Templates.Schemas}";
        public const string CreateSubmissionTemplate = $"{Root}/submissions/{{schemaName}}";

        public static string OpenApiJson(string documentName = "v1")
        {
            return $"{Root}/{Templates.OpenApiJson}".FormatWith(new
            {
                documentName = Uri.EscapeDataString(documentName)
            });
        }

        public static string OpenApiYaml(string documentName = "v1")
        {
            return $"{Root}/{Templates.OpenApiYaml}".FormatWith(new
            {
                documentName = Uri.EscapeDataString(documentName)
            });
        }

        public static string SchemaByName(string schemaName)
        {
            return $"{Root}/{Templates.SchemaByName}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName)
            });
        }

        public static string SchemaVersionDetail(string schemaName, int version)
        {
            return $"{Root}/{Templates.SchemaVersionDetail}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName),
                version
            });
        }

        public static string CreateSubmission(string schemaName, int? version = null)
        {
            var basePath = $"{Root}/{Templates.CreateSubmission}".FormatWith(new
            {
                schemaName = Uri.EscapeDataString(schemaName)
            });
            return version.HasValue
                ? $"{basePath}?version={version.Value}"
                : basePath;
        }

        public static string SubmissionStatus(Guid submissionId)
        {
            return $"{Root}/{Templates.SubmissionStatus}".FormatWith(new { submissionId });
        }

        public static string UpdateSubmission(Guid submissionId)
        {
            return $"{Root}/{Templates.UpdateSubmission}".FormatWith(new { submissionId });
        }

        public static string CheckSubmission(Guid submissionId)
        {
            return $"{Root}/{Templates.CheckSubmission}".FormatWith(new { submissionId });
        }

        public static string FinaliseSubmission(Guid submissionId)
        {
            return $"{Root}/{Templates.FinaliseSubmission}".FormatWith(new { submissionId });
        }

        public static string SubmissionFiles(Guid submissionId)
        {
            return $"{Root}/{Templates.SubmissionFiles}".FormatWith(new { submissionId });
        }

        public static string SubmissionFileDetail(Guid submissionId, Guid fileId)
        {
            return $"{Root}/{Templates.SubmissionFileDetail}".FormatWith(new { submissionId, fileId });
        }

        public static string SubmissionFileContent(Guid submissionId, Guid fileId)
        {
            return $"{Root}/{Templates.SubmissionFileContent}".FormatWith(new { submissionId, fileId });
        }
    }
}
