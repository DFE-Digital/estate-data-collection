using System.Net;
using System.Text;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.UseCases.Files.CleanupExpiredFileUploads;
using EstateDataCollection.Application.UseCases.Files.InitFileUpload;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.AzureFunctions.Admin.Middleware;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Admin.Security;
using EstateDataCollection.AzureFunctions.Public.Middleware;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Web.Middleware;
using EstateDataCollection.Common.Web.Models.Options;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.Security;

public sealed class Phase4SecurityHardeningTests
{
    [Fact]
    public void AdminCsp_Should_Not_Allow_UnsafeInline_For_Scripts_Or_Styles()
    {
        AdminSecurityHeadersMiddleware.BaselineContentSecurityPolicy.Should().Contain("script-src 'self'");
        AdminSecurityHeadersMiddleware.BaselineContentSecurityPolicy.Should().Contain("style-src 'self'");
        AdminSecurityHeadersMiddleware.BaselineContentSecurityPolicy.Should().NotContain("'unsafe-inline'");
    }

    [Fact]
    public async Task AdminCsrfTokenService_Should_Issue_Cookie_And_Validate_Matching_Token_And_Reject_Mismatch()
    {
        var csrfService = new AdminCsrfTokenService(msOptions.Create(new AdminAuthOptions
        {
            Mode = AdminAuthMode.EasyAuth,
            EnforceAntiForgeryToken = true,
            AntiForgeryKey = "unit-test-shared-secret-key-for-hmac-csrf"
        }));

        var middleware = new AdminSecurityHeadersMiddleware(
            msOptions.Create(new AdminAuthOptions
            {
                Mode = AdminAuthMode.EasyAuth,
                EnforceUiSameOriginCsrf = true,
                EnforceAntiForgeryToken = true
            }),
            NullLogger<AdminSecurityHeadersMiddleware>.Instance,
            csrfService);

        // 1. GET issues cookie + token on HttpContext.Items
        var getCtx = new DefaultHttpContext();
        getCtx.Request.Method = HttpMethods.Get;
        getCtx.Request.Scheme = "https";
        getCtx.Request.Host = new HostString("admin.edc.education.gov.uk");
        getCtx.Request.Path = "/manage/workbench";
        await middleware.InvokeHttpAsync(getCtx, () => Task.CompletedTask);

        getCtx.Items.TryGetValue(AdminCsrfTokenService.TokenItemKey, out var rawToken).Should().BeTrue();
        var issuedToken = rawToken.Should().BeOfType<string>().Subject;
        var nonce = issuedToken.Split('.')[0];

        // 2. POST with matching cookie + hidden form token succeeds
        var validPost = new DefaultHttpContext();
        validPost.Request.Method = HttpMethods.Post;
        validPost.Request.Scheme = "https";
        validPost.Request.Host = new HostString("admin.edc.education.gov.uk");
        validPost.Request.Path = "/manage/workbench/verify";
        validPost.Request.Headers["Origin"] = "https://admin.edc.education.gov.uk";
        validPost.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        validPost.Request.Headers["Cookie"] = $"{AdminCsrfTokenService.SecureCookieName}={nonce}";
        validPost.Request.ContentType = "application/x-www-form-urlencoded";
        validPost.Request.Body = new MemoryStream(
            Encoding.UTF8.GetBytes($"{AdminCsrfTokenService.FormFieldName}={Uri.EscapeDataString(issuedToken)}"));

        var validCalled = false;
        await middleware.InvokeHttpAsync(validPost, () =>
        {
            validCalled = true;
            return Task.CompletedTask;
        });
        validCalled.Should().BeTrue();
        validPost.Request.Body.Position.Should().Be(0, "middleware must rewind body stream after reading CSRF token");

        // 3. POST with forged token is blocked with 403
        var forgedPost = new DefaultHttpContext();
        forgedPost.Request.Method = HttpMethods.Post;
        forgedPost.Request.Scheme = "https";
        forgedPost.Request.Host = new HostString("admin.edc.education.gov.uk");
        forgedPost.Request.Path = "/manage/workbench/verify";
        forgedPost.Request.Headers["Origin"] = "https://admin.edc.education.gov.uk";
        forgedPost.Request.Headers["Cookie"] = $"{AdminCsrfTokenService.SecureCookieName}={nonce}";
        forgedPost.Request.Headers[AdminCsrfTokenService.HeaderName] = $"{nonce}.forged-signature";
        forgedPost.Response.Body = new MemoryStream();

        var forgedCalled = false;
        await middleware.InvokeHttpAsync(forgedPost, () =>
        {
            forgedCalled = true;
            return Task.CompletedTask;
        });
        forgedCalled.Should().BeFalse();
        forgedPost.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public void ForwardedProtoResolver_Should_Ignore_Spoofed_Headers_When_TrustedProxies_Configured()
    {
        var trustedProxies = new[] { "10.0.0.0/8", "192.168.10.5" };

        var untrusted = new DefaultHttpContext();
        untrusted.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.42");
        untrusted.Request.Scheme = "http";
        untrusted.Request.Headers["X-Forwarded-Proto"] = "https";
        untrusted.Request.Headers["X-Forwarded-For"] = "1.2.3.4";

        ForwardedProtoResolver.ResolveEffectiveScheme(untrusted.Request, trustedProxies).Should().Be("http");
        ForwardedProtoResolver.IsEffectiveHttps(untrusted.Request, trustedProxies).Should().BeFalse();
        ForwardedProtoResolver.ResolveClientIp(untrusted, trustedProxies).Should().Be("203.0.113.42");

        var trusted = new DefaultHttpContext();
        trusted.Connection.RemoteIpAddress = IPAddress.Parse("10.24.5.12");
        trusted.Request.Scheme = "http";
        trusted.Request.Headers["X-Forwarded-Proto"] = "https";
        trusted.Request.Headers["X-Forwarded-For"] = "198.51.100.7, 10.24.5.12";

        ForwardedProtoResolver.ResolveEffectiveScheme(trusted.Request, trustedProxies).Should().Be("https");
        ForwardedProtoResolver.IsEffectiveHttps(trusted.Request, trustedProxies).Should().BeTrue();
        ForwardedProtoResolver.ResolveClientIp(trusted, trustedProxies).Should().Be("198.51.100.7");
    }

    [Fact]
    public void PublicSecurityHeaders_Should_Not_Emit_Hsts_For_Spoofed_XForwardedProto_From_Untrusted_Ip()
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.99");
        ctx.Request.Scheme = "http";
        ctx.Request.Path = "/api/contracts";
        ctx.Request.Headers["X-Forwarded-Proto"] = "https";

        PublicSecurityHeadersMiddleware.ApplySecurityHeaders(ctx, ["10.0.0.0/8"]);

        ctx.Response.Headers.ContainsKey("Strict-Transport-Security").Should().BeFalse();
        ctx.Response.Headers["Cache-Control"].ToString().Should().Be("no-store");
    }

    [Fact]
    public async Task SurveyorActorPolicy_When_AllowLegacyUnownedSubmissions_False_Should_Fail_Closed_On_Unowned_Submission()
    {
        var strictPolicy = new SurveyorActorPolicy(msOptions.Create(new ActorPolicyOptions
        {
            AllowLegacyUnownedSubmissions = false
        }));

        var actor = Substitute.For<IActorContext>();
        actor.IsAuthenticated.Returns(true);
        actor.ActorType.Returns(ActorType.Surveyor);
        actor.OrganisationKey.Returns("so-acme");
        actor.ActorId.Returns("actor-1");

        var unownedResource = new SecurityResource(
            OwnerOrgKey: null,
            SchemaName: "edc-survey",
            ContractGroup: "edc");

        var denied = await strictPolicy.AuthoriseAsync(actor, unownedResource);
        denied.IsFailure.Should().BeTrue();
        denied.Error.Code.Should().Be("Submission.AccessDenied");

        var ownedResource = new SecurityResource(
            OwnerOrgKey: "so-acme",
            SchemaName: "edc-survey",
            ContractGroup: "edc");

        var allowed = await strictPolicy.AuthoriseAsync(actor, ownedResource);
        allowed.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void FileAwaitExternalScanWorkflowStep_BuildCorrelationKey_Should_Scope_By_SubmissionId_And_FileId()
    {
        var subA = Guid.CreateVersion7();
        var subB = Guid.CreateVersion7();
        var sharedFileId = Guid.CreateVersion7();

        var keyA = FileAwaitExternalScanWorkflowStep.BuildCorrelationKey(subA, sharedFileId);
        var keyB = FileAwaitExternalScanWorkflowStep.BuildCorrelationKey(subB, sharedFileId);

        keyA.Should().Be($"{subA:D}_{sharedFileId:D}");
        keyB.Should().Be($"{subB:D}_{sharedFileId:D}");
        keyA.Should().NotBe(keyB);
    }

    [Fact]
    public async Task InitFileUploadUseCase_Should_Return_Conflict_When_Submission_Lease_Is_Contended()
    {
        var submissionId = Guid.CreateVersion7();
        var session = SubmissionSession.Create("edc-survey", 1);

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var meta = SchemaMetadata.CreateDraft("edc-survey", 1, "{}");
        meta.MarkValidated();
        var resolvedSchema = new ResolvedSchema(meta, JsonSchemaCompiler.Compile("{}"));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        evalService.ResolveSchemaForSessionAsync(session, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));

        var leaseProvider = Substitute.For<ISubmissionLeaseProvider>();
        leaseProvider.TryAcquireLeaseAsync(session.SubmissionId, Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(Result<IAsyncDisposable?>.Failure(Error.Conflict("Submission.LeaseConflict", "Lease held.")));

        var sut = new InitFileUploadUseCase(
            infra,
            evalService,
            NullSubmissionFileStore.Instance,
            NullLandingBlobStore.Instance,
            NullSasTokenGenerator.Instance,
            Substitute.For<IPipelineDispatcher>(),
            Application.Workflow.Bookmarks.NullWorkflowBookmarkStore.Instance,
            msOptions.Create(new ValidationOptions()),
            msOptions.Create(new FileManagementOptions()),
            new InitFileUploadUseCaseInstrumentation(NullLogger<InitFileUploadUseCase>.Instance),
            actorContext: null,
            leaseProvider: leaseProvider);

        var result = await sut.ExecuteAsync(new InitFileUploadRequest(
            SubmissionId: submissionId,
            FileName: "photo.jpg",
            ContentType: "image/jpeg",
            SizeBytes: 1024));

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Code.Should().Be("Submission.LeaseConflict");
    }

    [Fact]
    public async Task RateLimitingMiddleware_Should_Return_429_With_RetryAfter_When_Limit_Exceeded()
    {
        using var middleware = new RateLimitingMiddleware(
            msOptions.Create(new RateLimitingOptions
            {
                Enabled = true,
                WindowSeconds = 60,
                WriteInitPermitLimit = 2,
                GeneralPermitLimit = 10,
                AnonymousPermitLimit = 10
            }),
            NullLogger<RateLimitingMiddleware>.Instance);

        for (var i = 0; i < 2; i++)
        {
            var okCtx = new DefaultHttpContext();
            okCtx.Request.Method = HttpMethods.Post;
            okCtx.Request.Path = "/api/submissions/edc-survey";
            okCtx.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-rate-test";

            var called = false;
            await middleware.InvokeHttpAsync(okCtx, () =>
            {
                called = true;
                return Task.CompletedTask;
            });
            called.Should().BeTrue();
        }

        var blockedCtx = new DefaultHttpContext();
        blockedCtx.Request.Method = HttpMethods.Post;
        blockedCtx.Request.Path = "/api/submissions/edc-survey";
        blockedCtx.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-rate-test";
        blockedCtx.Response.Body = new MemoryStream();

        var blockedCalled = false;
        await middleware.InvokeHttpAsync(blockedCtx, () =>
        {
            blockedCalled = true;
            return Task.CompletedTask;
        });

        blockedCalled.Should().BeFalse();
        blockedCtx.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        blockedCtx.Response.Headers["Retry-After"].ToString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task CleanupExpiredFileUploadsUseCase_Should_Expire_Overdue_Envelopes_And_Timeout_Bookmarks()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var fakeTime = new FixedTimeProvider(now);
        var submissionId = Guid.CreateVersion7();
        var fileId = Guid.CreateVersion7();
        var correlationKey = FileAwaitExternalScanWorkflowStep.BuildCorrelationKey(submissionId, fileId);
        var landingBlob = $"{submissionId:D}/{fileId:D}";

        var expiredBookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.CreateVersion7(),
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = FileAwaitExternalScanWorkflowStep.Address,
            WaitingForEvent = "FileScanVerdictReceived",
            CorrelationKey = correlationKey,
            EntityType = "SubmissionFile",
            EntityRef = new Dictionary<string, string>
            {
                ["submissionId"] = submissionId.ToString(),
                ["fileId"] = fileId.ToString()
            },
            SuspendedAtUtc = now.AddHours(-2),
            ExpiresAtUtc = now.AddMinutes(-30),
            Status = WorkflowBookmarkStatus.Suspended,
            UpdatedAtUtc = now.AddHours(-2)
        };

        var expiredEnvelope = SubmissionFileEnvelope.Create(
            submissionId: submissionId,
            ownerOrgKey: "so-test",
            originalFileName: "stale.pdf",
            sanitisedFileName: "stale.pdf",
            extension: ".pdf",
            declaredContentType: "application/pdf",
            declaredSizeBytes: 2048,
            createdAtUtc: now.AddHours(-2),
            uploadExpiresAtUtc: now.AddHours(-1),
            landingBlobName: landingBlob,
            fileId: fileId);

        var bookmarkStore = Substitute.For<IWorkflowBookmarkStore>();
        bookmarkStore.ListAsync(PipelineNames.FileUploadPreflight, WorkflowBookmarkStatus.Suspended, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<WorkflowSuspensionBookmark>>.Success([expiredBookmark]));
        bookmarkStore.GetAsync(PipelineNames.FileUploadPreflight, correlationKey, Arg.Any<CancellationToken>())
            .Returns(Result<WorkflowBookmarkRecord?>.Success(new WorkflowBookmarkRecord(expiredBookmark, "\"etag-bm\"")));
        bookmarkStore.SaveAsync(Arg.Any<WorkflowSuspensionBookmark>(), "\"etag-bm\"", Arg.Any<CancellationToken>())
            .Returns(call => Result<WorkflowBookmarkRecord>.Success(
                new WorkflowBookmarkRecord(call.Arg<WorkflowSuspensionBookmark>(), "\"etag-bm-2\"")));

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.GetEnvelopeAsync(submissionId, fileId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileRecord?>.Success(new SubmissionFileRecord(expiredEnvelope, "\"etag-env\"")));
        fileStore.SaveEnvelopeAsync(Arg.Any<SubmissionFileEnvelope>(), "\"etag-env\"", Arg.Any<CancellationToken>())
            .Returns(call => Result<SubmissionFileRecord>.Success(
                new SubmissionFileRecord(call.Arg<SubmissionFileEnvelope>(), "\"etag-env-2\"")));

        var landingStore = Substitute.For<ILandingBlobStore>();
        landingStore.DeleteLandingBlobAsync(landingBlob, Arg.Any<CancellationToken>())
            .Returns(Result<bool>.Success(true));

        var sut = new CleanupExpiredFileUploadsUseCase(bookmarkStore, fileStore, landingStore, fakeTime);
        var result = await sut.ExecuteAsync(new CleanupExpiredFileUploadsRequest());

        result.IsSuccess.Should().BeTrue();
        result.Value.BookmarksInspected.Should().Be(1);
        result.Value.BookmarksTimedOut.Should().Be(1);
        result.Value.EnvelopesExpired.Should().Be(1);
        result.Value.LandingBlobsDeleted.Should().Be(1);
        result.Value.ErrorsEncountered.Should().Be(0);
        expiredEnvelope.Status.Should().Be(SubmissionFileStatus.Expired);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
