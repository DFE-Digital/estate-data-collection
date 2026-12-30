using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases.Workflow.GetValidationEngines;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Domain;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Common.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Dialects;

/// <summary>
/// Architecture and behavioural tests for the Contract Dialect Plugin Pattern (ADR 0035):
/// assembly isolation, priority ordering, Null Object fallback, strongly-typed attachment bags,
/// segregated opt-in capability discovery, idempotent assembly-anchored DI registration,
/// and introspection endpoint exposure.
/// </summary>
public sealed class ContractDialectPatternTests
{
    [Fact]
    public void Core_Assemblies_Should_Have_Zero_References_Or_Types_Coupled_To_Any_Dialect_Plugin()
    {
        var coreAssemblies = new[]
        {
            typeof(Result).Assembly,
            typeof(SchemaValidationPolicy).Assembly,
            typeof(Application.DependencyInjection).Assembly,
            typeof(OdcsContractParser).Assembly
        };

        foreach (var coreAssembly in coreAssemblies)
        {
            var dialectRefs = coreAssembly.GetReferencedAssemblies()
                .Where(a => a.Name is not null &&
                            a.Name.Contains(".Dialects.", StringComparison.OrdinalIgnoreCase))
                .Select(a => a.Name)
                .ToList();

            dialectRefs.Should().BeEmpty(
                $"core assembly {coreAssembly.GetName().Name} must never reference any dialect plugin assembly");

            var edcTypes = coreAssembly.GetTypes()
                .Where(t => t.Name.StartsWith("Edc", StringComparison.OrdinalIgnoreCase) ||
                            (t.Namespace?.Contains(".Edc", StringComparison.OrdinalIgnoreCase) == true))
                .Select(t => t.FullName)
                .ToList();

            edcTypes.Should().BeEmpty(
                $"core assembly {coreAssembly.GetName().Name} must not contain DfE/EDC dialect types");
        }
    }

    private sealed class DummyHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public void Registered_Dialects_Should_Have_Unique_Ids_Valid_Descriptors_And_Build_Cleanly_With_Strict_DI()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true",
                ["Blob:Schema:ContainerName"] = "schemas",
                ["Blob:Schema:DraftContainerName"] = "draft-schemas",
                ["Blob:Submission:PayloadContainerName"] = "payloads",
                ["Blob:Submission:ProcessedContainerName"] = "processed",
                ["CdeView:Provider"] = "Composite",
                ["CdeView:DefaultConnector"] = "blob-static"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<IHostEnvironment>(new DummyHostEnvironment());
        services.AddApplication();
        services.AddDomain();
        services.AddInfrastructure(config);
        services.AddContractDialect<EdcSurveyEnvelopeV1Dialect>();
        // Calling twice verifies idempotency (TryAddEnumerable)
        services.AddContractDialect<EdcSurveyEnvelopeV1Dialect>();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        using var scope = provider.CreateScope();

        var dialects = scope.ServiceProvider.GetRequiredService<IContractDialectRegistry>().GetAll();
        var descriptors = scope.ServiceProvider.GetRequiredService<IContractDialectRegistry>().GetDescriptors();
        var fnCatalog = scope.ServiceProvider.GetRequiredService<IRuleFunctionRegistry>().GetCatalog();

        dialects.Should().ContainSingle(d => d.DialectId == EdcSurveyEnvelopeV1Dialect.Id);
        dialects.Should().NotContain(d => d is NullContractDialect);
        dialects.Select(d => d.DialectId).Should().OnlyHaveUniqueItems();
        dialects.Select(d => d.Priority).Should().OnlyHaveUniqueItems();
        descriptors.Should().HaveCount(dialects.Count);

        foreach (var descriptor in descriptors)
        {
            descriptor.DialectId.Should().NotBeNullOrWhiteSpace();
            descriptor.DisplayName.Should().NotBeNullOrWhiteSpace();
            descriptor.Version.Should().NotBeNullOrWhiteSpace();
            descriptor.Priority.Should().BeGreaterThanOrEqualTo(0);
            descriptor.Capabilities.Should().NotBeEmpty();
        }

        // Idempotency check: 14 std-core + 21 edc-envelope-v1 = 35 functions, never doubled
        fnCatalog.Should().HaveCount(35);
    }

    [Fact]
    public void Registry_Should_Order_By_Ascending_Priority_And_Fallback_To_NullContractDialect()
    {
        var lowPriority = new PriorityStubDialect("low-priority", priority: 200, matchAll: true);
        var highPriority = new PriorityStubDialect("high-priority", priority: 10, matchAll: true);

        // Pass in reverse priority order plus NullContractDialect to verify filtering & sorting
        var registry = new ContractDialectRegistry([lowPriority, NullContractDialect.Instance, highPriority]);

        registry.GetAll().Select(d => d.DialectId).Should().Equal("high-priority", "low-priority");
        registry.GetAll().Should().NotContain(d => d is NullContractDialect);

        var matched = registry.ResolveJsonSchema(new JsonObject());
        matched.DialectId.Should().Be("high-priority");
        matched.IsNullDialect().Should().BeFalse();

        var emptyRegistry = ContractDialectRegistry.Default;
        var nullResolved = emptyRegistry.ResolveJsonSchema(new JsonObject());
        nullResolved.Should().BeSameAs(NullContractDialect.Instance);
        nullResolved.IsNullDialect().Should().BeTrue();
        nullResolved.AsCapability<IDialectSchemaParser>().Should().BeNull();
        nullResolved.AsCapability<IDialectPolicyProvider>().Should().BeNull();
        nullResolved.AsCapability<IDialectContractAnalyser>().Should().BeNull();
        nullResolved.AsCapability<IDialectRuleEvaluator>().Should().BeNull();
        nullResolved.AsCapability<IDialectEntityExtractor>().Should().BeNull();
    }

    [Fact]
    public void DialectAttachmentBag_Should_Support_Typed_Keys_Immutability_Merging_And_PrimaryDialect_Resolution()
    {
        var keyA = DialectAttachmentKey<AttachmentPayloadA>.Create("dialect-a", "contract");
        var keyB = DialectAttachmentKey<AttachmentPayloadB>.Create("dialect-a", "refdata");
        var wrongTypeKey = DialectAttachmentKey<AttachmentPayloadB>.Create("dialect-a", "contract");

        var bag1 = DialectAttachmentBag.Create(keyA, new AttachmentPayloadA("v1"));
        var bag2 = DialectAttachmentBag.Create(keyB, new AttachmentPayloadB(42));
        var merged = DialectAttachmentBag.Merge(bag1, bag2)!;

        // Immutability check
        bag1.Count.Should().Be(1);
        bag1.Contains(keyB).Should().BeFalse();

        // Typed retrieval & ownership
        merged.Count.Should().Be(2);
        merged.PrimaryDialectId.Should().Be("dialect-a");
        merged.ContainsDialect("DIALECT-A").Should().BeTrue();
        merged.GetRequired(keyA).Tag.Should().Be("v1");
        merged.GetRequired(keyB).Count.Should().Be(42);
        merged.TryGet(wrongTypeKey, out var mismatched).Should().BeFalse();
        mismatched.Should().BeNull();

        // Fast-path resolution via PrimaryDialectId
        var dialectA = new PolicyOnlyDialect("dialect-a", priority: 20);
        var registry = new ContractDialectRegistry([dialectA]);
        registry.ResolveAttachments(merged).Should().BeSameAs(dialectA);

        // Missing attachment throws clearly
        var act = () => DialectAttachmentBag.Empty.GetRequired(keyA);
        act.Should().Throw<InvalidOperationException>().WithMessage("*dialect-a:contract*");
    }

    [Fact]
    public void ContractDialectBase_Should_AutoDiscover_Implemented_Capabilities_On_Descriptor()
    {
        var policyOnly = new PolicyOnlyDialect("policy-only-v1", priority: 30);
        policyOnly.Descriptor.Capabilities.Should().Equal(ContractDialectCapabilityNames.PolicyDefaults);
        policyOnly.Descriptor.DefaultCheckSeverities.Should().BeNull();

        var edcDialect = new EdcSurveyEnvelopeV1Dialect();
        edcDialect.Descriptor.DialectId.Should().Be(EdcSurveyEnvelopeV1Dialect.Id);
        edcDialect.Descriptor.Version.Should().Be("1.1.0");
        edcDialect.Descriptor.Priority.Should().Be(50);
        edcDialect.Descriptor.Capabilities.Should().Equal(
            ContractDialectCapabilityNames.SchemaParsing,
            ContractDialectCapabilityNames.PolicyDefaults,
            ContractDialectCapabilityNames.ContractAnalysis,
            ContractDialectCapabilityNames.RuleEvaluation,
            ContractDialectCapabilityNames.EntityExtraction);
        edcDialect.Descriptor.DefaultCheckSeverities.Should().NotBeNull();
        edcDialect.Descriptor.DefaultCheckSeverities!.Count.Should().Be(11);
    }

    [Fact]
    public async Task Introspection_UseCases_Should_Expose_Registered_ContractDialectDescriptors()
    {
        var dialectRegistry = ContractDialectAssemblyLoader.CreateDialectRegistry(typeof(EdcSurveyEnvelopeV1Dialect).Assembly);

        // 1. GetValidationEnginesUseCase
        var payloadValidationService = Substitute.For<IPayloadValidationService>();
        payloadValidationService.GetRegisteredEngines().Returns([]);
        var enginesUseCase = new GetValidationEnginesUseCase(payloadValidationService, dialectRegistry);
        var enginesResult = (await enginesUseCase.ExecuteAsync(new GetValidationEnginesRequest())).ShouldSucceed();

        enginesResult.Dialects.Should().ContainSingle(d =>
            d.DialectId == EdcSurveyEnvelopeV1Dialect.Id &&
            d.Capabilities.Contains(ContractDialectCapabilityNames.RuleEvaluation));

        // 2. GetWorkflowCatalogUseCase
        var dispatcher = Substitute.For<IPipelineDispatcher>();
        dispatcher.GetRegisteredSteps().Returns([]);
        dispatcher.GetRegisteredDefinitions().Returns([]);
        var logicValidator = Substitute.For<IBusinessLogicValidator>();
        logicValidator.GetRegisteredEngines().Returns([]);
        var analyser = Substitute.For<IContractConsistencyAnalyser>();
        analyser.Descriptor.Returns(new WorkflowEngineDescriptor("consistency", "Consistency", "consistency", "desc"));
        var schemaRegistry = Substitute.For<ISchemaRegistry>();
        schemaRegistry.ListSchemasAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<IReadOnlyList<SchemaMetadata>>.Success([])));

        var catalogUseCase = new GetWorkflowCatalogUseCase(
            dispatcher,
            logicValidator,
            analyser,
            schemaRegistry,
            Options.Create(new ValidationOptions()),
            Options.Create(new ContractGroupOptions()),
            dialectRegistry: dialectRegistry);

        var catalogResult = (await catalogUseCase.ExecuteAsync(new GetWorkflowCatalogRequest())).ShouldSucceed();
        catalogResult.Dialects.Should().ContainSingle(d =>
            d.DialectId == EdcSurveyEnvelopeV1Dialect.Id &&
            d.Version == "1.1.0");
    }

    private sealed record AttachmentPayloadA(string Tag);
    private sealed record AttachmentPayloadB(int Count);

    private sealed class PriorityStubDialect(string id, int priority, bool matchAll) : ContractDialectBase
    {
        public override string DialectId => id;
        public override int Priority => priority;
        public override string DisplayName => id;
        public override bool MatchesJsonSchema(JsonObject rootSchemaObj) => matchAll;
    }

    private sealed class PolicyOnlyDialect(string id, int priority) : ContractDialectBase, IDialectPolicyProvider
    {
        public override string DialectId => id;
        public override int Priority => priority;
        public override string DisplayName => "Policy Only Dialect";

        public SchemaIdentifierConfig GetDefaultIdentifierConfig(
            ResolvedSchema? schema = null,
            DialectAttachmentBag? dialectAttachments = null) =>
            new() { Type = "CustomId", JsonPointer = "/id", Required = true };
    }
}
