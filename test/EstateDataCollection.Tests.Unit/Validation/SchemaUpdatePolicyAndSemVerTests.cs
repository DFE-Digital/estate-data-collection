using AwesomeAssertions;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Validation;

public sealed class SchemaUpdatePolicyAndSemVerTests
{
    private readonly SchemaUpdatePolicyEvaluator _evaluator = new();

    [Theory]
    [InlineData("1.2.3", 1, 2, 3, null, "1.2.3")]
    [InlineData("v2.0.1", 2, 0, 1, null, "2.0.1")]
    [InlineData("V0.1.0-beta.1", 0, 1, 0, "beta.1", "0.1.0-beta.1")]
    [InlineData("1.0.0+build.42", 1, 0, 0, null, "1.0.0")]
    public void SemanticVersionValue_TryParse_Should_Parse_Valid_SemVer_Strings(
        string raw,
        int major,
        int minor,
        int patch,
        string? preRelease,
        string formatted)
    {
        SemanticVersionValue.TryParse(raw, out var parsed).Should().BeTrue();
        parsed.Major.Should().Be(major);
        parsed.Minor.Should().Be(minor);
        parsed.Patch.Should().Be(patch);
        parsed.PreRelease.Should().Be(preRelease);
        parsed.ToString().Should().Be(formatted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1")]
    [InlineData("1.2")]
    [InlineData("01.2.3")]
    [InlineData("not-a-version")]
    public void SemanticVersionValue_TryParse_Should_Reject_Invalid_Inputs(string? raw)
    {
        SemanticVersionValue.TryParse(raw, out _).Should().BeFalse();
    }

    [Fact]
    public void SemanticVersionValue_CompareTo_Should_Respect_SemVer2_Precedence()
    {
        var ordered = new[]
        {
            SemanticVersionValue.Parse("1.0.0-alpha.1"),
            SemanticVersionValue.Parse("1.0.0-alpha.2"),
            SemanticVersionValue.Parse("1.0.0-alpha.beta"),
            SemanticVersionValue.Parse("1.0.0-beta"),
            SemanticVersionValue.Parse("1.0.0"),
            SemanticVersionValue.Parse("1.0.1"),
            SemanticVersionValue.Parse("1.1.0"),
            SemanticVersionValue.Parse("2.0.0")
        };

        for (var i = 0; i < ordered.Length - 1; i++)
        {
            ordered[i].CompareTo(ordered[i + 1]).Should().BeNegative();
            ordered[i + 1].CompareTo(ordered[i]).Should().BePositive();
        }
    }

    [Fact]
    public void SemanticVersionValue_ClassifyBumpFrom_And_IncrementPatch_Should_Classify_Accurately()
    {
        var v100 = SemanticVersionValue.Parse("1.0.0");

        v100.ClassifyBumpFrom(null).Should().Be(SemVerBumpKind.Initial);
        SemanticVersionValue.Parse("1.0.1").ClassifyBumpFrom(v100).Should().Be(SemVerBumpKind.Patch);
        SemanticVersionValue.Parse("1.1.0").ClassifyBumpFrom(v100).Should().Be(SemVerBumpKind.Minor);
        SemanticVersionValue.Parse("2.0.0").ClassifyBumpFrom(v100).Should().Be(SemVerBumpKind.Major);
        SemanticVersionValue.Parse("1.0.0").ClassifyBumpFrom(v100).Should().Be(SemVerBumpKind.SameOrLower);
        SemanticVersionValue.Parse("0.9.9").ClassifyBumpFrom(v100).Should().Be(SemVerBumpKind.SameOrLower);

        SemanticVersionValue.Parse("1.2.3-rc.1").IncrementPatch().Should().Be(new SemanticVersionValue(1, 2, 4));
    }

    [Fact]
    public void SemanticVersionValue_PinPatterns_Should_Build_And_Match_All_Strategies()
    {
        var baseVer = SemanticVersionValue.Parse("1.2.0");

        var exact = baseVer.BuildPinPattern(InFlightPinningStrategy.ExactVersion);
        var floatPatch = baseVer.BuildPinPattern(InFlightPinningStrategy.FloatPatch);
        var floatMinor = baseVer.BuildPinPattern(InFlightPinningStrategy.FloatMinor);
        var floatLatest = baseVer.BuildPinPattern(InFlightPinningStrategy.FloatLatestActive);

        exact.Should().Be("1.2.0");
        floatPatch.Should().Be("1.2.*");
        floatMinor.Should().Be("1.*");
        floatLatest.Should().Be("*");

        SemanticVersionValue.Parse("1.2.0").MatchesPinPattern(exact).Should().BeTrue();
        SemanticVersionValue.Parse("1.2.1").MatchesPinPattern(exact).Should().BeFalse();

        SemanticVersionValue.Parse("1.2.5").MatchesPinPattern(floatPatch).Should().BeTrue();
        SemanticVersionValue.Parse("1.3.0").MatchesPinPattern(floatPatch).Should().BeFalse();
        SemanticVersionValue.Parse("2.2.0").MatchesPinPattern(floatPatch).Should().BeFalse();

        SemanticVersionValue.Parse("1.9.4").MatchesPinPattern(floatMinor).Should().BeTrue();
        SemanticVersionValue.Parse("2.0.0").MatchesPinPattern(floatMinor).Should().BeFalse();

        SemanticVersionValue.Parse("9.8.7").MatchesPinPattern(floatLatest).Should().BeTrue();
    }

    [Fact]
    public void EvaluateIngestion_SubmissionDefault_Should_Stage_Bumps_And_Reject_SameOrLower()
    {
        var profile = ContractGroupProfile.CreateSubmissionDefault();
        var v1 = new SchemaMetadataBuilder()
            .WithName("school-census")
            .WithVersion(1)
            .WithGroup(ContractGroupNames.Submission)
            .WithSemanticVersion("1.0.0")
            .Build();

        var initial = _evaluator.EvaluateIngestion(profile, "school-census", "1.0.0", []);
        initial.Action.Should().Be(SchemaIngestionAction.StageAsValidated);
        initial.BumpKind.Should().Be(SemVerBumpKind.Initial);
        initial.AssignedInternalVersion.Should().Be(1);

        var patch = _evaluator.EvaluateIngestion(profile, "school-census", "1.0.1", [v1]);
        patch.Action.Should().Be(SchemaIngestionAction.StageAsValidated);
        patch.BumpKind.Should().Be(SemVerBumpKind.Patch);
        patch.AssignedInternalVersion.Should().Be(2);

        var duplicate = _evaluator.EvaluateIngestion(profile, "school-census", "1.0.0", [v1]);
        duplicate.Action.Should().Be(SchemaIngestionAction.Reject);
        duplicate.BumpKind.Should().Be(SemVerBumpKind.SameOrLower);
        duplicate.RejectionReason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void EvaluateIngestion_QaIngestDefault_Should_AutoActivate_Patch_And_Stage_Minor_And_Major()
    {
        var profile = TestContractGroups.CreateInternalGovernedProfile();
        var v1 = new SchemaMetadataBuilder()
            .WithName("school-qa-in")
            .WithVersion(1)
            .WithGroup(TestContractGroups.InternalGoverned)
            .WithSemanticVersion("1.2.0")
            .Build();

        var patch = _evaluator.EvaluateIngestion(profile, "school-qa-in", "1.2.1", [v1]);
        patch.Action.Should().Be(SchemaIngestionAction.AutoActivate);
        patch.BumpKind.Should().Be(SemVerBumpKind.Patch);
        patch.AssignedInternalVersion.Should().Be(2);

        var minor = _evaluator.EvaluateIngestion(profile, "school-qa-in", "1.3.0", [v1]);
        minor.Action.Should().Be(SchemaIngestionAction.StageAsValidated);
        minor.BumpKind.Should().Be(SemVerBumpKind.Minor);

        var major = _evaluator.EvaluateIngestion(profile, "school-qa-in", "2.0.0", [v1]);
        major.Action.Should().Be(SchemaIngestionAction.StageAsValidated);
        major.BumpKind.Should().Be(SemVerBumpKind.Major);
    }

    [Fact]
    public void EvaluateIngestion_QaResultsDefault_Should_AutoIncrement_Patch_When_SameOrLower()
    {
        var profile = TestContractGroups.CreateInternalRapidProfile();
        var v1 = new SchemaMetadataBuilder()
            .WithName("qa-output")
            .WithVersion(1)
            .WithGroup(TestContractGroups.InternalRapid)
            .WithSemanticVersion("1.0.0")
            .Build();

        var initial = _evaluator.EvaluateIngestion(profile, "qa-output", "1.0.0", []);
        initial.Action.Should().Be(SchemaIngestionAction.AutoActivate);

        var sameVersion = _evaluator.EvaluateIngestion(profile, "qa-output", "1.0.0", [v1]);
        sameVersion.Action.Should().Be(SchemaIngestionAction.AutoActivate);
        sameVersion.BumpKind.Should().Be(SemVerBumpKind.SameOrLower);
        sameVersion.EffectiveSemanticVersion.Should().Be("1.0.1");
        sameVersion.BaselineSemanticVersion.Should().Be("1.0.0");
        sameVersion.AssignedInternalVersion.Should().Be(2);

        var major = _evaluator.EvaluateIngestion(profile, "qa-output", "2.0.0", [v1]);
        major.Action.Should().Be(SchemaIngestionAction.StageAsValidated);
    }

    [Fact]
    public void EvaluateActivation_MissingEffectiveDatePolicies_Should_Enforce_Require_Warn_And_SilentDefault()
    {
        var now = DateTimeOffset.UtcNow;
        var candidate = new SchemaMetadataBuilder().WithName("survey").WithVersion(1).Unscheduled().Build();

        // 1. RequireExplicitDate -> Blocked
        var strictProfile = ContractGroupProfile.CreateSubmissionDefault();
        strictProfile.UpdatePolicy.MissingEffectiveDate = MissingEffectiveDatePolicy.RequireExplicitDate;

        var blocked = _evaluator.EvaluateActivation(
            strictProfile,
            candidate,
            requestedEffectiveFromUtc: null,
            requestedEffectiveToUtc: null,
            requestedState: SchemaLifecycleState.Active,
            existingVersions: [candidate],
            nowUtc: now);

        blocked.Outcome.Should().Be(SchemaActivationPolicyOutcome.Blocked);
        blocked.BlockingError!.Code.Should().Be(ErrorCodes.SchemaEffectiveDateRequired.GetName());

        // 2. WarnAndPrompt without confirmation -> RequiresConfirmation
        var warnProfile = ContractGroupProfile.CreateSubmissionDefault();
        warnProfile.UpdatePolicy.MissingEffectiveDate = MissingEffectiveDatePolicy.WarnAndPrompt;

        var prompt = _evaluator.EvaluateActivation(
            warnProfile,
            candidate,
            requestedEffectiveFromUtc: null,
            requestedEffectiveToUtc: null,
            requestedState: SchemaLifecycleState.Active,
            existingVersions: [candidate],
            confirmMissingEffectiveDate: false,
            nowUtc: now);

        prompt.Outcome.Should().Be(SchemaActivationPolicyOutcome.RequiresConfirmation);
        prompt.ConfirmationPrompt!.MissingEffectiveDateWarning.Should().BeTrue();
        prompt.ConfirmationPrompt.HasActiveVersionConflict.Should().BeFalse();

        // 3. WarnAndPrompt with confirmation -> Allowed with resolved now
        var confirmed = _evaluator.EvaluateActivation(
            warnProfile,
            candidate,
            requestedEffectiveFromUtc: null,
            requestedEffectiveToUtc: null,
            requestedState: SchemaLifecycleState.Active,
            existingVersions: [candidate],
            confirmMissingEffectiveDate: true,
            nowUtc: now);

        confirmed.Outcome.Should().Be(SchemaActivationPolicyOutcome.Allowed);
        confirmed.ResolvedEffectiveFromUtc.Should().Be(now);

        // 4. DefaultToImmediateUtcNow -> Allowed silently
        var silentProfile = TestContractGroups.CreateInternalRapidProfile();
        var silent = _evaluator.EvaluateActivation(
            silentProfile,
            candidate,
            requestedEffectiveFromUtc: null,
            requestedEffectiveToUtc: null,
            requestedState: SchemaLifecycleState.Active,
            existingVersions: [candidate],
            nowUtc: now);

        silent.Outcome.Should().Be(SchemaActivationPolicyOutcome.Allowed);
        silent.ResolvedEffectiveFromUtc.Should().Be(now);
    }

    [Fact]
    public void EvaluateActivation_ActiveVersionConflictPolicies_Should_Enforce_All_Policy_Modes()
    {
        var now = DateTimeOffset.UtcNow;
        var activeV1 = new SchemaMetadataBuilder()
            .WithName("survey")
            .WithVersion(1)
            .WithSemanticVersion("1.0.0")
            .WithEffectiveFrom(now.AddDays(-5))
            .Build();
        var candidateV2 = new SchemaMetadataBuilder()
            .WithName("survey")
            .WithVersion(2)
            .WithSemanticVersion("1.1.0")
            .Unscheduled()
            .Build();

        // Block
        var blockProfile = ContractGroupProfile.CreateSubmissionDefault();
        blockProfile.UpdatePolicy.ExistingActiveVersion = ActiveVersionConflictPolicy.Block;
        var blocked = _evaluator.EvaluateActivation(
            blockProfile, candidateV2, now, null, SchemaLifecycleState.Active, [activeV1, candidateV2], nowUtc: now);
        blocked.Outcome.Should().Be(SchemaActivationPolicyOutcome.Blocked);
        blocked.BlockingError!.Code.Should().Be(ErrorCodes.SchemaActiveVersionConflict.GetName());

        // WarnAndPrompt
        var warnProfile = ContractGroupProfile.CreateSubmissionDefault();
        var warned = _evaluator.EvaluateActivation(
            warnProfile, candidateV2, now, null, SchemaLifecycleState.Active, [activeV1, candidateV2], nowUtc: now);
        warned.Outcome.Should().Be(SchemaActivationPolicyOutcome.RequiresConfirmation);
        warned.ConfirmationPrompt!.HasActiveVersionConflict.Should().BeTrue();
        warned.ConfirmationPrompt.ActiveVersions.Should().ContainSingle(v => v.Version == 1 && v.SemanticVersion == "1.0.0");
        warned.ConfirmationPrompt.AllowedResolutions.Should().HaveCount(4);

        // AutoRetirePrevious
        var autoRetire = ContractGroupProfile.CreateSubmissionDefault();
        autoRetire.UpdatePolicy.ExistingActiveVersion = ActiveVersionConflictPolicy.AutoRetirePrevious;
        var retiredDecision = _evaluator.EvaluateActivation(
            autoRetire, candidateV2, now, null, SchemaLifecycleState.Active, [activeV1, candidateV2], nowUtc: now);
        retiredDecision.Outcome.Should().Be(SchemaActivationPolicyOutcome.Allowed);
        retiredDecision.VersionsToRetire.Should().ContainSingle(v => v.Version == 1);

        // AutoDeprecatePrevious
        var autoDeprecate = ContractGroupProfile.CreateSubmissionDefault();
        autoDeprecate.UpdatePolicy.ExistingActiveVersion = ActiveVersionConflictPolicy.AutoDeprecatePrevious;
        var deprecateDecision = _evaluator.EvaluateActivation(
            autoDeprecate, candidateV2, now, null, SchemaLifecycleState.Active, [activeV1, candidateV2], nowUtc: now);
        deprecateDecision.Outcome.Should().Be(SchemaActivationPolicyOutcome.Allowed);
        deprecateDecision.VersionsToDeprecate.Should().ContainSingle(v => v.Version == 1);

        // AllowParallel
        var parallel = ContractGroupProfile.CreateSubmissionDefault();
        parallel.UpdatePolicy.ExistingActiveVersion = ActiveVersionConflictPolicy.AllowParallel;
        var parallelDecision = _evaluator.EvaluateActivation(
            parallel, candidateV2, now, null, SchemaLifecycleState.Active, [activeV1, candidateV2], nowUtc: now);
        parallelDecision.Outcome.Should().Be(SchemaActivationPolicyOutcome.Allowed);
        parallelDecision.VersionsToRetire.Should().BeEmpty();
        parallelDecision.VersionsToDeprecate.Should().BeEmpty();
    }

    [Fact]
    public void EvaluateActivation_ExplicitConflictResolutions_Should_Handle_All_Four_Choices()
    {
        var now = DateTimeOffset.UtcNow;
        var profile = ContractGroupProfile.CreateSubmissionDefault();
        var activeV1 = new SchemaMetadataBuilder().WithName("survey").WithVersion(1).WithEffectiveFrom(now.AddDays(-2)).Build();
        var candidateV2 = new SchemaMetadataBuilder().WithName("survey").WithVersion(2).Unscheduled().Build();

        var retire = _evaluator.EvaluateActivation(
            profile, candidateV2, now, null, SchemaLifecycleState.Active, [activeV1, candidateV2],
            conflictResolution: ActiveVersionConflictResolution.RetirePreviousImmediately, nowUtc: now);
        retire.Outcome.Should().Be(SchemaActivationPolicyOutcome.Allowed);
        retire.VersionsToRetire.Should().ContainSingle(v => v.Version == 1);

        var deprecate = _evaluator.EvaluateActivation(
            profile, candidateV2, now, null, SchemaLifecycleState.Active, [activeV1, candidateV2],
            conflictResolution: ActiveVersionConflictResolution.DeprecatePrevious, nowUtc: now);
        deprecate.Outcome.Should().Be(SchemaActivationPolicyOutcome.Allowed);
        deprecate.VersionsToDeprecate.Should().ContainSingle(v => v.Version == 1);

        var runParallel = _evaluator.EvaluateActivation(
            profile, candidateV2, now, null, SchemaLifecycleState.Active, [activeV1, candidateV2],
            conflictResolution: ActiveVersionConflictResolution.RunInParallel, nowUtc: now);
        runParallel.Outcome.Should().Be(SchemaActivationPolicyOutcome.Allowed);
        runParallel.VersionsToRetire.Should().BeEmpty();
        runParallel.VersionsToDeprecate.Should().BeEmpty();

        var scheduleWithoutFuture = _evaluator.EvaluateActivation(
            profile, candidateV2, now, null, SchemaLifecycleState.Active, [activeV1, candidateV2],
            conflictResolution: ActiveVersionConflictResolution.ScheduleInstead, nowUtc: now);
        scheduleWithoutFuture.Outcome.Should().Be(SchemaActivationPolicyOutcome.RequiresConfirmation);

        var futureDate = now.AddDays(5);
        var scheduleWithFuture = _evaluator.EvaluateActivation(
            profile, candidateV2, futureDate, null, SchemaLifecycleState.Scheduled, [activeV1, candidateV2],
            conflictResolution: ActiveVersionConflictResolution.ScheduleInstead, nowUtc: now);
        scheduleWithFuture.Outcome.Should().Be(SchemaActivationPolicyOutcome.Allowed);
        scheduleWithFuture.ResolvedEffectiveFromUtc.Should().Be(futureDate);
        scheduleWithFuture.VersionsToRetire.Should().BeEmpty();
    }
}
