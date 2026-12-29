namespace EstateDataCollection.Tests.Common.Builders.Contracts;

/// <summary>
/// Fluent in-memory builder for ODCS v3.2.0 contracts, companion reference-data YAML,
/// Pre-Survey variants, and the external JSON Schema for DfE's EDC Survey Envelope v1.1.0 dialect.
/// Mutates a decoupled <see cref="OdcsContractSpec"/> and delegates all YAML formatting to
/// <see cref="OdcsYamlBuilder"/>.
/// </summary>
public sealed class EdcSurveyV1ContractBuilder
{
    public const string DefaultContractId = "edc-nonccd";
    public const string DefaultCollectionId = "EDC-NONCCD";
    public const string DefaultContractVersion = "2.0.0";
    public const string DefaultEnvelopeSchemaVersion = "1.1.0";
    public const string PreSurveyContractId = "edc-nonccd-pre-survey";

    private const string DefaultWorkbookFile = "EDC_Functional_Proforma_NonCCD_v2.0.xlsm";
    private const string DefaultWorkbookVersion = "2.0";
    private const string DefaultWorkbookSha256 = "1843bc5b8530e1fd9c91159c78f19c654b25f55c0d870bd11a9dfbaa455f985a";

    private static readonly OdcsYamlBuilder YamlBuilder = new();
    private static readonly Lazy<string> CachedNonCcdReferenceDataYaml =
        new(() => NonCcd().BuildReferenceDataYaml());
    private static readonly Lazy<string> CachedPreSurveyReferenceDataYaml =
        new(() => PreSurvey().BuildReferenceDataYaml());

    private readonly OdcsContractSpec _spec;

    private EdcSurveyV1ContractBuilder(OdcsContractSpec spec)
    {
        _spec = spec;
    }

    public static string NonCcdReferenceDataYaml => CachedNonCcdReferenceDataYaml.Value;

    public static string PreSurveyReferenceDataYaml => CachedPreSurveyReferenceDataYaml.Value;

    public static string ComputeSha256Hex(string content) => OdcsYamlBuilder.ComputeSha256Hex(content);

    // -------------------------------------------------------------------------
    // Presets
    // -------------------------------------------------------------------------

    /// <summary>
    /// Starts from the complete Non-CCD v2.0 contract preset (7 location levels, 5 sections,
    /// 7 reference-data lists, 22 questions covering all built-in CEL functions, and matching
    /// companion reference data).
    /// </summary>
    public static EdcSurveyV1ContractBuilder NonCcd()
    {
        var spec = new OdcsContractSpec
        {
            Id = DefaultContractId,
            Name = "Non-CCD proforma v2.0: contextual, structural, safety and works",
            Version = DefaultContractVersion,
            ContractCreatedTs = "2026-12-21T00:00:00Z",
            SourceWorkbook = CreateDefaultWorkbook(),
            Collection = new CollectionSpec
            {
                Id = DefaultCollectionId,
                Name = "Non-CCD proforma v2.0",
                ProformaVersion = "2.0",
                Status = "IN_REVIEW",
                Frequency = "ROLLING_5YR",
                DataCategories = ["Contextual", "Structural", "Critical safety"]
            },
            Envelope = CreateFullEnvelope(),
            ReferenceDataLink = new ReferenceDataLinkSpec
            {
                File = "nonccd.reference-data.yaml",
                Contains = ["elementCatalogue"]
            },
            ReferenceData = new EdcReferenceDataSpec
            {
                ContractId = DefaultContractId,
                ContractVersion = DefaultContractVersion,
                CollectionId = DefaultCollectionId,
                SourceWorkbook = CreateDefaultWorkbook()
            },
            RootLevel = "ESTABLISHMENT",
            EvidenceTags =
            [
                "Material safety issue",
                "Priority issue",
                "RAAC",
                "Structural element type Photo",
                "Structural safety issue"
            ]
        };

        return new EdcSurveyV1ContractBuilder(spec)
            .AddLocationLevel("ESTABLISHMENT", l => l
                .Name("Establishment")
                .HierarchyOrder(1)
                .MandatoryInHierarchy(true)
                .MultiplePerParent(false))
            .AddLocationLevel("SITE", l => l
                .Name("Site")
                .HierarchyOrder(2)
                .ParentLevels("ESTABLISHMENT")
                .TypeLists("SITE_REF")
                .MandatoryInHierarchy(true)
                .MultiplePerParent(true))
            .AddLocationLevel("BLOCK", l => l
                .Name("Block")
                .HierarchyOrder(3)
                .ParentLevels("SITE")
                .TypeLists("BLOCK_REF")
                .MultiplePerParent(true))
            .AddLocationLevel("FLOOR", l => l
                .Name("Floor")
                .HierarchyOrder(4)
                .ParentLevels("BLOCK")
                .MultiplePerParent(true))
            .AddLocationLevel("ELEMENT", l => l
                .Name("Structural Element")
                .HierarchyOrder(5)
                .ParentLevels("SITE", "BLOCK", "FLOOR")
                .TypeLists("CDR_ELEMENT", "CDR_SUB_ELEMENT", "CDR_CONSTRUCTION_TYPE", "CDR_STRUCTURAL_ELEMENT")
                .MultiplePerParent(true)
                .ElementRequired(true))
            .AddLocationLevel("ISSUE", l => l
                .Name("Safety / Priority Issue")
                .HierarchyOrder(6)
                .ParentLevels("ESTABLISHMENT")
                .MultiplePerParent(true)
                .Kind("record"))
            .AddLocationLevel("FLOOD_EVENT", l => l
                .Name("Flood Event")
                .HierarchyOrder(7)
                .ParentLevels("SITE")
                .MultiplePerParent(true)
                .Kind("record"))
            .AddSection("NC-01", s => s
                .Name("Context and General")
                .Category("CONTEXTUAL")
                .TargetLevel("ESTABLISHMENT")
                .DisplayOrder(1))
            .AddSection("NC-02", s => s
                .Name("Site Survey")
                .Category("STRUCTURAL")
                .TargetLevel("SITE")
                .DisplayOrder(2))
            .AddSection("NC-03", s => s
                .Name("Block Survey")
                .Category("STRUCTURAL")
                .TargetLevel("BLOCK")
                .DisplayOrder(3))
            .AddSection("NC-04", s => s
                .Name("Safety Issues")
                .Category("CRITICAL_SAFETY")
                .TargetLevel("ISSUE")
                .DisplayOrder(4))
            .AddSection("NC-05", s => s
                .Name("Flood Resilience")
                .Category("RESILIENCE")
                .TargetLevel("FLOOD_EVENT")
                .DisplayOrder(5))
            .AddRefDataList("YES_NO", l => l
                .Name("Yes or No")
                .Kind("ANSWER")
                .AddValue("YES", "Yes")
                .AddValue("NO", "No"))
            .AddRefDataList("SITE_REF", l => l
                .Name("Site Reference")
                .Kind("LOCATION_TYPE")
                .AddValue("EFA1", "Site 1")
                .AddValue("EFA2", "Site 2"))
            .AddRefDataList("BLOCK_REF", l => l
                .Name("Block Reference")
                .Kind("LOCATION_TYPE")
                .AddValue("EFAA", "Block A")
                .AddValue("EFAB", "Block B"))
            .AddRefDataList("CDR_ELEMENT", l => l.Name("CDR Element").Kind("CLASSIFICATION"))
            .AddRefDataList("CDR_SUB_ELEMENT", l => l.Name("CDR Sub Element").Kind("CLASSIFICATION"))
            .AddRefDataList("CDR_CONSTRUCTION_TYPE", l => l.Name("CDR Construction Type").Kind("CLASSIFICATION"))
            .AddRefDataList("CDR_STRUCTURAL_ELEMENT", l => l.Name("CDR Structural Element").Kind("CLASSIFICATION"))
            .AddQuestion("Q-NC001", q => q
                .Placement("QP-NC001", "NC-01", 1, "NC-01.1")
                .Text("Establishment Name")
                .AnswerType("TEXT")
                .Mandatory()
                .AddRule("RA-001", "VR-MAND", r => r
                    .Name("Mandatory establishment name")
                    .Type("MANDATORY")
                    .Cel("notBlank(answer('Q-NC001'))")
                    .Message("Establishment name is required.")))
            .AddQuestion("Q-NC002", q => q
                .Placement("QP-NC002", "NC-01", 2, "NC-01.2")
                .Text("Has RAAC been identified?")
                .AnswerType("SINGLE_SELECT")
                .AnswerList("YES_NO")
                .Mandatory()
                .AddRule("RA-002", "VR-MAND", r => r
                    .Name("Mandatory RAAC indicator")
                    .Type("MANDATORY")
                    .Cel("notBlank(answer('Q-NC002'))")
                    .Message("RAAC indicator is required.")))
            .AddQuestion("Q-NC003", q => q
                .Placement("QP-NC003", "NC-01", 3, "NC-01.3")
                .Text("RAAC mitigation summary")
                .AnswerType("TEXT")
                .Conditional("answer('Q-NC002') == 'YES'")
                .AddRule("RA-003", "VR-COND", r => r
                    .Name("Conditional RAAC summary")
                    .Type("CONDITIONAL_MANDATORY")
                    .Cel("!(answer('Q-NC002') == 'YES') || notBlank(answer('Q-NC003'))")
                    .Message("RAAC mitigation summary is required when RAAC is identified.")))
            .AddQuestion("Q-NC004", q => q
                .Placement("QP-NC004", "NC-01", 4, "NC-01.4")
                .Text("Number of main meters")
                .AnswerType("INTEGER")
                .Optional()
                .AddRule("RA-004", "VR-NONNEG", r => r
                    .Name("Non-negative quantity")
                    .Type("RANGE")
                    .Trigger("ON_ENTRY")
                    .Cel("answer('Q-NC004') >= 0")
                    .Message("Quantity must be zero or positive.")))
            .AddQuestion("Q-NC005", q => q
                .Placement("QP-NC005", "NC-01", 5, "NC-01.5")
                .Text("Most recent inspection date")
                .AnswerType("DATE")
                .Optional()
                .AddRule("RA-005", "VR-NOT-FUTURE", r => r
                    .Name("Date not in future")
                    .Type("RANGE")
                    .Trigger("ON_ENTRY")
                    .Cel("answer('Q-NC005') <= submissionDate()")
                    .Message("Date cannot be in the future.")))
            .AddQuestion("Q-NC006", q => q
                .Placement("QP-NC006", "NC-01", 6, "NC-01.6")
                .Text("Short summary note")
                .AnswerType("TEXT")
                .Format("Max 50 characters")
                .Optional()
                .AddRule("RA-006", "VR-MAXLEN", r => r
                    .Name("Max 50 chars")
                    .Type("FORMAT")
                    .Trigger("ON_ENTRY")
                    .Cel("size(answer('Q-NC006')) <= 50")
                    .Parameter("max", "50")
                    .Message("Short summary must be 50 characters or fewer.")))
            .AddQuestion("Q-NC007", q => q
                .Placement("QP-NC007", "NC-01", 7, "NC-01.7")
                .Text("RAAC photographic evidence confirmation")
                .AnswerType("SINGLE_SELECT")
                .AnswerList("YES_NO")
                .Optional()
                .AddRule("RA-007", "VR-EVIDENCE", r => r
                    .Name("Required RAAC photo")
                    .Type("EVIDENCE")
                    .Cel("!(answer('Q-NC007') == 'YES') || countEvidence('Q-NC007', 'RAAC') >= 1")
                    .Message("At least one RAAC photo is required.")))
            .AddQuestion("Q-NC008", q => q
                .Placement("QP-NC008", "NC-01", 8, "NC-01.8")
                .Text("School URN confirmation")
                .AnswerType("TEXT")
                .Mandatory()
                .AddRule("RA-008", "VR-PATTERN", r => r
                    .Name("Six-digit URN format")
                    .Type("FORMAT")
                    .Trigger("ON_ENTRY")
                    .Cel("matches(answer('Q-NC008'), '^[0-9]{6}$')")
                    .Message("URN must be exactly 6 digits.")))
            .AddQuestion("Q-NC009", q => q
                .Placement("QP-NC009", "NC-01", 9, "NC-01.9")
                .Text("Measured site area (hectares)")
                .AnswerType("DECIMAL")
                .Optional()
                .AddRule("RA-009", "VR-DECIMALS", r => r
                    .Name("Max 2 decimal places")
                    .Type("FORMAT")
                    .Trigger("ON_ENTRY")
                    .Cel("decimalPlaces(answer('Q-NC009')) <= 2")
                    .Message("Area may have at most 2 decimal places.")))
            .AddQuestion("Q-NC010", q => q
                .Placement("QP-NC010", "NC-01", 10, "NC-01.10")
                .Text("Plain text surveyor remarks")
                .AnswerType("LONG_TEXT")
                .Optional()
                .AddRule("RA-010", "VR-NO-MARKUP", r => r
                    .Name("No HTML markup")
                    .Type("FORMAT")
                    .Trigger("ON_ENTRY")
                    .Cel("!matches(answer('Q-NC010'), '<[^>]+>')")
                    .Message("Plain text must not contain HTML markup.")))
            .AddQuestion("Q-NC011", q => q
                .Placement("QP-NC011", "NC-02", 11, "NC-02.1")
                .Text("Confirm site reference")
                .AnswerType("SINGLE_SELECT")
                .AnswerList("SITE_REF")
                .TargetLevel("SITE")
                .Optional()
                .AddRule("RA-011", "VR-SELF-REF", r => r
                    .Name("Own site reference must match recordRef")
                    .Type("REFERENTIAL")
                    .Cel("answer('Q-NC011') == recordRef()")
                    .Message("Site reference answer must match this site's own reference.")))
            .AddQuestion("Q-NC012", q => q
                .Placement("QP-NC012", "NC-04", 12, "NC-04.1")
                .Text("Safety issue reference ID")
                .AnswerType("TEXT")
                .TargetLevel("ISSUE")
                .Mandatory()
                .AddRule("RA-012A", "VR-SELF-ID", r => r
                    .Name("Issue ID must match recordKey")
                    .Type("REFERENTIAL")
                    .Cel("answer('Q-NC012') == recordKey()")
                    .Message("Issue ID must match this issue record's businessKey."))
                .AddRule("RA-012B", "VR-MAX-RECORDS", r => r
                    .Name("Max 5 issue records")
                    .Type("CROSS_FIELD")
                    .Cel("answeredCount('Q-NC012') <= 5")
                    .Message("At most 5 issue records may be submitted.")))
            .AddQuestion("Q-NC013", q => q
                .Placement("QP-NC013", "NC-01", 13, "NC-01.11")
                .Text("Sites in conservation area")
                .AnswerType("MULTI_SELECT")
                .AnswerList("SITE_REF")
                .Optional()
                .AddRule("RA-013", "VR-LOCATION", r => r
                    .Name("Selected site must exist in submission")
                    .Type("REFERENTIAL")
                    .Cel("codes(answer('Q-NC013')).all(r, locationExists(r))")
                    .Message("Every referenced site must exist in the submission.")))
            .AddQuestion("Q-NC014", q => q
                .Placement("QP-NC014", "NC-02", 14, "NC-02.2")
                .Text("Blocks with DEC certificate")
                .AnswerType("MULTI_SELECT")
                .AnswerList("BLOCK_REF")
                .TargetLevel("SITE")
                .Optional()
                .AddRule("RA-014", "VR-FOLLOW-ON", r => r
                    .Name("Selected blocks must answer DEC rating")
                    .Type("CROSS_FIELD")
                    .Cel("refs('Q-NC014').all(r, notBlank(answerAt(r, 'Q-NC015')))")
                    .Message("Every block selected for DEC must have a DEC rating recorded.")))
            .AddQuestion("Q-NC015", q => q
                .Placement("QP-NC015", "NC-03", 15, "NC-03.1")
                .Text("Block DEC rating")
                .AnswerType("TEXT")
                .TargetLevel("BLOCK")
                .Optional())
            .AddQuestion("Q-NC016", q => q
                .Placement("QP-NC016", "NC-01", 16, "NC-01.12")
                .Text("Count of metered assets")
                .AnswerType("INTEGER")
                .Optional()
                .AddRule("RA-016", "VR-COUNT-MATCH", r => r
                    .Name("Asset ID count must match stated count")
                    .Type("CROSS_FIELD")
                    .Cel("answer('Q-NC016') == count(answers('Q-NC017'))")
                    .Message("Number of asset IDs must match the stated asset count.")))
            .AddQuestion("Q-NC017", q => q
                .Placement("QP-NC017", "NC-01", 17, "NC-01.13")
                .Text("Metered asset identifier")
                .AnswerType("TEXT")
                .AllowMultiple()
                .Optional()
                .AddRule("RA-017", "VR-UNIQUE-ACROSS", r => r
                    .Name("Asset IDs must be unique across submission")
                    .Type("UNIQUENESS")
                    .Cel("uniqueAcross('Q-NC017')")
                    .Message("Asset identifiers must not be duplicated.")))
            .AddQuestion("Q-NC018", q => q
                .Placement("QP-NC018", "NC-01", 18, "NC-01.14")
                .Text("Survey start date")
                .AnswerType("DATE")
                .Optional())
            .AddQuestion("Q-NC019", q => q
                .Placement("QP-NC019", "NC-01", 19, "NC-01.15")
                .Text("Survey finish date")
                .AnswerType("DATE")
                .Optional()
                .AddRule("RA-019", "VR-DATE-AFTER", r => r
                    .Name("Finish date on or after start date")
                    .Type("CROSS_FIELD")
                    .Cel("!notBlank(answer('Q-NC018')) || answer('Q-NC019') >= answer('Q-NC018')")
                    .Message("Finish date cannot be before start date.")))
            .AddQuestion("Q-NC020", q => q
                .Placement("QP-NC020", "NC-04", 20, "NC-04.2")
                .Text("Structural issue description")
                .AnswerType("TEXT")
                .TargetLevel("ISSUE")
                .Optional()
                .AddRule("RA-020", "VR-NOT-BOTH", r => r
                    .Name("Cannot be both structural and material")
                    .Type("CROSS_FIELD")
                    .Cel("!(notBlank(answer('Q-NC020')) && notBlank(answer('Q-NC021')))")
                    .Message("An issue cannot record both structural and material classifications.")))
            .AddQuestion("Q-NC021", q => q
                .Placement("QP-NC021", "NC-04", 21, "NC-04.3")
                .Text("Material safety issue description")
                .AnswerType("TEXT")
                .TargetLevel("ISSUE")
                .Optional())
            .AddQuestion("Q-NC022", q => q
                .Placement("QP-NC022", "NC-05", 22, "NC-05.1")
                .Text("Flood event window")
                .AnswerType("COMPOSITE")
                .TargetLevel("FLOOD_EVENT")
                .Optional()
                .AddRule("RA-022", "VR-PART-CHECK", r => r
                    .Name("Flood finish date on or after start date")
                    .Type("CROSS_FIELD")
                    .Cel("part(answer('Q-NC022'), 'finishDate') >= part(answer('Q-NC022'), 'startDate')")
                    .Message("Flood finish date cannot precede flood start date.")));
    }

    /// <summary>
    /// Starts from the Non-CCD Pre-Survey v2.0 contract preset (derived from <c>edc-nonccd</c>
    /// with <c>VR-EVIDENCE</c> excluded and a single establishment-level question).
    /// </summary>
    public static EdcSurveyV1ContractBuilder PreSurvey()
    {
        var spec = new OdcsContractSpec
        {
            Id = PreSurveyContractId,
            Name = "Non-CCD Pre-Survey v2.0",
            Version = DefaultContractVersion,
            Collection = new CollectionSpec
            {
                Id = "EDC-NONCCD-PRE",
                Name = "Non-CCD Pre-Survey v2.0",
                ProformaVersion = "2.0",
                Status = "IN_REVIEW",
                Frequency = "ROLLING_5YR"
            },
            PreSurvey = new PreSurveySpec
            {
                DerivedFrom = DefaultContractId,
                ExcludedRules =
                [
                    new PreSurveyExcludedRuleSpec
                    {
                        RuleId = "VR-EVIDENCE",
                        Reason = "Photos are captured during site survey"
                    }
                ]
            },
            Envelope = new EnvelopeSpec
            {
                AnswerValueField = new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["TEXT"] = "valueText",
                    ["SINGLE_SELECT"] = "valueCode"
                }
            },
            ReferenceDataLink = new ReferenceDataLinkSpec
            {
                File = "nonccd-pre-survey.reference-data.yaml",
                Contains = ["elementCatalogue"]
            },
            ReferenceData = new EdcReferenceDataSpec
            {
                ContractId = PreSurveyContractId,
                ContractVersion = DefaultContractVersion,
                CollectionId = "EDC-NONCCD-PRE",
                SourceWorkbook = CreateDefaultWorkbook()
            },
            RootLevel = "ESTABLISHMENT"
        };

        return new EdcSurveyV1ContractBuilder(spec)
            .AddLocationLevel("ESTABLISHMENT", l => l
                .Name("Establishment")
                .HierarchyOrder(1)
                .MandatoryInHierarchy(true)
                .MultiplePerParent(false))
            .AddSection("NC-01", s => s
                .Name("Pre-Survey Context")
                .Category("CONTEXTUAL")
                .TargetLevel("ESTABLISHMENT")
                .DisplayOrder(1))
            .AddQuestion("Q-NC001", q => q
                .Placement("QP-NC001", "NC-01", 1, "NC-01.1")
                .Text("Establishment Name")
                .AnswerType("TEXT")
                .Mandatory()
                .AddRule("RA-001", "VR-MAND", r => r
                    .Name("Mandatory establishment name")
                    .Type("MANDATORY")
                    .Cel("notBlank(answer('Q-NC001'))")
                    .Message("Establishment name is required.")));
    }

    /// <summary>
    /// Starts from a minimal valid EDC Survey Envelope v1.1.0 contract (single ESTABLISHMENT level,
    /// single section, single mandatory TEXT question, full answerValueField map, no companion
    /// reference data link). Ideal for focused unit tests that only add the constructs under test.
    /// </summary>
    public static EdcSurveyV1ContractBuilder Minimal()
    {
        var spec = new OdcsContractSpec
        {
            Id = "edc-minimal",
            Name = "Minimal EDC Survey v1.1.0",
            Version = "1.0.0",
            Collection = new CollectionSpec
            {
                Id = "EDC-MINIMAL",
                Name = "Minimal EDC Survey",
                ProformaVersion = "1.0",
                Status = "IN_REVIEW",
                Frequency = "ANNUAL"
            },
            Envelope = CreateFullEnvelope(),
            RootLevel = "ESTABLISHMENT"
        };

        return new EdcSurveyV1ContractBuilder(spec)
            .AddLocationLevel("ESTABLISHMENT", l => l
                .Name("Establishment")
                .HierarchyOrder(1)
                .MandatoryInHierarchy(true)
                .MultiplePerParent(false))
            .AddSection("NC-01", s => s
                .Name("General")
                .Category("CONTEXTUAL")
                .TargetLevel("ESTABLISHMENT")
                .DisplayOrder(1))
            .AddQuestion("Q-NC001", q => q
                .Placement("QP-NC001", "NC-01", 1, "NC-01.1")
                .Text("Establishment Name")
                .AnswerType("TEXT")
                .Mandatory()
                .AddRule("RA-001", "VR-MAND", r => r
                    .Name("Mandatory establishment name")
                    .Type("MANDATORY")
                    .Cel("notBlank(answer('Q-NC001'))")
                    .Message("Establishment name is required.")));
    }

    // -------------------------------------------------------------------------
    // Fluent Mutators
    // -------------------------------------------------------------------------

    public EdcSurveyV1ContractBuilder WithContractId(string contractId)
    {
        _spec.Id = contractId;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithName(string name)
    {
        _spec.Name = name;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithVersion(string version)
    {
        _spec.Version = version;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithTenant(string tenant)
    {
        _spec.Tenant = tenant;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithDomain(string domain)
    {
        _spec.Domain = domain;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithContractCreatedTs(string? contractCreatedTs)
    {
        _spec.ContractCreatedTs = contractCreatedTs;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithSourceWorkbook(SourceWorkbookSpec? workbook)
    {
        _spec.SourceWorkbook = workbook;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithCollection(Action<CollectionSpec> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(_spec.Collection);
        return this;
    }

    public EdcSurveyV1ContractBuilder WithPreSurvey(PreSurveySpec? preSurvey)
    {
        _spec.PreSurvey = preSurvey;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithEnvelope(Action<EnvelopeSpec> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(_spec.Envelope);
        return this;
    }

    public EdcSurveyV1ContractBuilder WithRootLevel(string rootLevel)
    {
        _spec.RootLevel = rootLevel;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithEvidenceTags(params string[] tags)
    {
        _spec.EvidenceTags = [.. tags];
        return this;
    }

    public EdcSurveyV1ContractBuilder WithoutEvidenceTags()
    {
        _spec.EvidenceTags = null;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithFilePolicy(bool enabled = true)
    {
        _spec.FilePolicy = new FilePolicySpec { Enabled = enabled };
        return this;
    }

    public EdcSurveyV1ContractBuilder WithoutFilePolicy()
    {
        _spec.FilePolicy = null;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithReferenceData(Action<ReferenceDataSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _spec.ReferenceData ??= new EdcReferenceDataSpec
        {
            ContractId = _spec.Id,
            ContractVersion = _spec.Version,
            CollectionId = _spec.Collection.Id
        };
        _spec.ReferenceDataLink ??= new ReferenceDataLinkSpec();

        configure(new ReferenceDataSpecBuilder(_spec.ReferenceData, _spec.ReferenceDataLink));
        return this;
    }

    public EdcSurveyV1ContractBuilder WithReferenceDataSha256(string sha256)
    {
        _spec.ReferenceDataLink ??= new ReferenceDataLinkSpec();
        _spec.ReferenceDataLink.Sha256Override = sha256;
        return this;
    }

    public EdcSurveyV1ContractBuilder WithoutReferenceData()
    {
        _spec.ReferenceDataLink = null;
        _spec.ReferenceData = null;
        return this;
    }

    public EdcSurveyV1ContractBuilder AddLocationLevel(string code, Action<LocationLevelSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var level = new LocationLevelSpec
        {
            Code = code,
            Name = code,
            HierarchyOrder = _spec.LocationLevels.Count + 1
        };
        configure(new LocationLevelSpecBuilder(level));
        _spec.LocationLevels.Add(level);
        return this;
    }

    public EdcSurveyV1ContractBuilder UpdateLocationLevel(string code, Action<LocationLevelSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var level = _spec.LocationLevels.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Location level '{code}' was not found in the contract spec.");
        configure(new LocationLevelSpecBuilder(level));
        return this;
    }

    public EdcSurveyV1ContractBuilder RemoveLocationLevel(string code)
    {
        _spec.LocationLevels.RemoveAll(l => string.Equals(l.Code, code, StringComparison.Ordinal));
        return this;
    }

    public EdcSurveyV1ContractBuilder AddSection(string id, Action<SectionSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var section = new SectionSpec
        {
            Id = id,
            Name = id,
            DisplayOrder = _spec.Sections.Count + 1
        };
        configure(new SectionSpecBuilder(section));
        _spec.Sections.Add(section);
        return this;
    }

    public EdcSurveyV1ContractBuilder UpdateSection(string id, Action<SectionSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var section = _spec.Sections.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Section '{id}' was not found in the contract spec.");
        configure(new SectionSpecBuilder(section));
        return this;
    }

    public EdcSurveyV1ContractBuilder RemoveSection(string id)
    {
        _spec.Sections.RemoveAll(s => string.Equals(s.Id, id, StringComparison.Ordinal));
        return this;
    }

    public EdcSurveyV1ContractBuilder AddRefDataList(string id, Action<RefDataListSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var list = new RefDataListSpec
        {
            Id = id,
            Name = id
        };
        configure(new RefDataListSpecBuilder(list));
        _spec.RefDataLists.Add(list);
        return this;
    }

    public EdcSurveyV1ContractBuilder UpdateRefDataList(string id, Action<RefDataListSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var list = _spec.RefDataLists.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"RefDataList '{id}' was not found in the contract spec.");
        configure(new RefDataListSpecBuilder(list));
        return this;
    }

    public EdcSurveyV1ContractBuilder RemoveRefDataList(string id)
    {
        _spec.RefDataLists.RemoveAll(l => string.Equals(l.Id, id, StringComparison.Ordinal));
        return this;
    }

    public EdcSurveyV1ContractBuilder AddQuestion(string questionId, Action<QuestionSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var nextOrder = _spec.Questions.Count + 1;
        var defaultPlacementId = questionId.StartsWith("Q-", StringComparison.Ordinal)
            ? $"QP-{questionId[2..]}"
            : $"QP-{questionId}";

        var question = new QuestionSpec
        {
            Id = defaultPlacementId,
            QuestionId = questionId,
            SectionId = _spec.Sections.Count > 0 ? _spec.Sections[0].Id : "NC-01",
            DisplayOrder = nextOrder,
            FieldRef = $"NC-01.{nextOrder}",
            Text = questionId
        };
        configure(new QuestionSpecBuilder(question));
        _spec.Questions.Add(question);
        return this;
    }

    public EdcSurveyV1ContractBuilder UpdateQuestion(string questionId, Action<QuestionSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var question = _spec.Questions.FirstOrDefault(q => string.Equals(q.QuestionId, questionId, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Question '{questionId}' was not found in the contract spec.");
        configure(new QuestionSpecBuilder(question));
        return this;
    }

    public EdcSurveyV1ContractBuilder RemoveQuestion(string questionId)
    {
        _spec.Questions.RemoveAll(q => string.Equals(q.QuestionId, questionId, StringComparison.Ordinal));
        return this;
    }

    public EdcSurveyV1ContractBuilder AddExtraCustomProperty(string property, object? value)
    {
        _spec.ExtraCustomProperties.Add((property, value));
        return this;
    }

    // -------------------------------------------------------------------------
    // Terminal Build Methods
    // -------------------------------------------------------------------------

    public OdcsContractSpec BuildSpec() => _spec;

    public string BuildYaml() => YamlBuilder.BuildContract(_spec);

    public string BuildReferenceDataYaml()
    {
        if (_spec.ReferenceData is null)
        {
            throw new InvalidOperationException(
                "This contract spec does not have companion ReferenceData configured. Call WithReferenceData(...) first.");
        }

        return YamlBuilder.BuildReferenceData(_spec.ReferenceData);
    }

    public (string ContractYaml, string ReferenceDataYaml) BuildPair()
    {
        var refDataYaml = BuildReferenceDataYaml();
        var contractYaml = YamlBuilder.BuildContract(_spec, refDataYaml);
        return (contractYaml, refDataYaml);
    }

    // -------------------------------------------------------------------------
    // Convenience Static Wrappers (preserved for existing callers)
    // -------------------------------------------------------------------------

    public static string BuildNonCcdOdcsYaml(
        string contractId = DefaultContractId,
        bool includeDraftDefects = false,
        bool includeEnabledFilePolicy = false)
    {
        var builder = NonCcd().WithContractId(contractId);

        if (includeDraftDefects)
        {
            builder.WithDraftDefects();
        }

        if (includeEnabledFilePolicy)
        {
            builder.WithFilePolicy(enabled: true);
        }

        return builder.BuildYaml();
    }

    public static string BuildPreSurveyOdcsYaml() => PreSurvey().BuildYaml();

    public static string BuildExternalSubmissionSchemaJson() => """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:dfe:edc:submission-schema:1.1.0",
          "type": "object",
          "additionalProperties": false,
          "properties": {
            "schemaVersion": { "type": "string" },
            "submissionId": { "type": "string" },
            "collectionId": { "type": "string" },
            "contractId": { "type": "string" },
            "contractVersion": { "type": "string" },
            "rootEntityId": { "type": "string" },
            "status": { "type": "string" },
            "createdAt": { "type": "string" },
            "submittedAt": { "type": "string" },
            "submittedBy": { "type": "object" },
            "entities": { "type": "array" },
            "answerSets": { "type": "array" },
            "evidence": { "type": "array" },
            "validationResults": { "type": "array" }
          }
        }
        """;

    private static SourceWorkbookSpec CreateDefaultWorkbook() => new()
    {
        File = DefaultWorkbookFile,
        Version = DefaultWorkbookVersion,
        Sha256 = DefaultWorkbookSha256
    };

    private static EnvelopeSpec CreateFullEnvelope() => new()
    {
        SchemaId = "urn:dfe:edc:submission-schema:1.1.0",
        SchemaVersion = DefaultEnvelopeSchemaVersion,
        AnswerValueField = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["TEXT"] = "valueText",
            ["LONG_TEXT"] = "valueText",
            ["INTEGER"] = "valueInteger",
            ["DECIMAL"] = "valueNumber",
            ["CURRENCY"] = "valueNumber",
            ["DATE"] = "valueDate",
            ["BOOLEAN"] = "valueBoolean",
            ["SINGLE_SELECT"] = "valueCode",
            ["MULTI_SELECT"] = "valueCodes",
            ["COMPOSITE"] = "valueParts",
            ["REFERENCE"] = "valueReference",
            ["FILE"] = "valueEvidenceIds",
            ["DERIVED"] = null
        },
        RuleEngine = "cel"
    };

    internal static string? InferDefaultValueField(string answerType) => answerType switch
    {
        "TEXT" or "LONG_TEXT" => "valueText",
        "INTEGER" => "valueInteger",
        "DECIMAL" or "CURRENCY" => "valueNumber",
        "DATE" => "valueDate",
        "BOOLEAN" => "valueBoolean",
        "SINGLE_SELECT" => "valueCode",
        "MULTI_SELECT" => "valueCodes",
        "COMPOSITE" => "valueParts",
        "REFERENCE" => "valueReference",
        "FILE" => "valueEvidenceIds",
        "DERIVED" => null,
        _ => "valueText"
    };
}

// -----------------------------------------------------------------------------
// Fluent Sub-Builders
// -----------------------------------------------------------------------------

public sealed class LocationLevelSpecBuilder(LocationLevelSpec spec)
{
    public LocationLevelSpecBuilder Name(string name) { spec.Name = name; return this; }
    public LocationLevelSpecBuilder HierarchyOrder(int order) { spec.HierarchyOrder = order; return this; }
    public LocationLevelSpecBuilder ParentLevels(params string[] parentLevels) { spec.ParentLevels = [.. parentLevels]; return this; }
    public LocationLevelSpecBuilder TypeLists(params string[] typeLists) { spec.TypeLists = [.. typeLists]; return this; }
    public LocationLevelSpecBuilder MandatoryInHierarchy(bool value = true) { spec.MandatoryInHierarchy = value; return this; }
    public LocationLevelSpecBuilder MultiplePerParent(bool value = true) { spec.MultiplePerParent = value; return this; }
    public LocationLevelSpecBuilder ElementRequired(bool value = true) { spec.ElementRequired = value; return this; }
    public LocationLevelSpecBuilder Kind(string kind) { spec.Kind = kind; return this; }
    public LocationLevelSpecBuilder UsedByCollection(bool value = true) { spec.UsedByCollection = value; return this; }
}

public sealed class SectionSpecBuilder(SectionSpec spec)
{
    public SectionSpecBuilder Name(string name) { spec.Name = name; return this; }
    public SectionSpecBuilder Category(string category) { spec.Category = category; return this; }
    public SectionSpecBuilder TargetLevel(string targetLevel) { spec.TargetLevel = targetLevel; return this; }
    public SectionSpecBuilder DisplayOrder(int order) { spec.DisplayOrder = order; return this; }
}

public sealed class RefDataListSpecBuilder(RefDataListSpec spec)
{
    public RefDataListSpecBuilder Name(string name) { spec.Name = name; return this; }
    public RefDataListSpecBuilder Kind(string kind) { spec.Kind = kind; return this; }

    public RefDataListSpecBuilder AddValue(
        string code,
        string label,
        bool active = true,
        bool? exclusive = null,
        string? parentCode = null)
    {
        spec.Values.Add(new RefDataValueSpec
        {
            Code = code,
            Label = label,
            Active = active,
            Exclusive = exclusive,
            ParentCode = parentCode
        });
        return this;
    }

    public RefDataListSpecBuilder ClearValues()
    {
        spec.Values.Clear();
        return this;
    }
}

public sealed class QuestionSpecBuilder(QuestionSpec spec)
{
    public QuestionSpecBuilder Placement(string placementId, string sectionId, int order, string? fieldRef = null)
    {
        spec.Id = placementId;
        spec.SectionId = sectionId;
        spec.DisplayOrder = order;
        spec.FieldRef = fieldRef ?? $"{sectionId}.{order}";
        return this;
    }

    public QuestionSpecBuilder Text(string text) { spec.Text = text; return this; }

    public QuestionSpecBuilder AnswerType(string answerType, string? valueField = null)
    {
        spec.AnswerType = answerType;
        spec.ValueField = valueField ?? EdcSurveyV1ContractBuilder.InferDefaultValueField(answerType);
        return this;
    }

    public QuestionSpecBuilder ValueField(string? valueField) { spec.ValueField = valueField; return this; }
    public QuestionSpecBuilder AnswerList(string? answerListId) { spec.AnswerListId = answerListId; return this; }
    public QuestionSpecBuilder Format(string? format) { spec.Format = format; return this; }
    public QuestionSpecBuilder AllowMultiple(bool allowMultiple = true) { spec.AllowMultiple = allowMultiple; return this; }
    public QuestionSpecBuilder TargetLevel(string targetLevel) { spec.TargetLevel = targetLevel; return this; }

    public QuestionSpecBuilder Mandatory()
    {
        spec.Mandatory = "Y";
        spec.ConditionCel = null;
        return this;
    }

    public QuestionSpecBuilder Optional()
    {
        spec.Mandatory = "N";
        spec.ConditionCel = null;
        return this;
    }

    public QuestionSpecBuilder Conditional(string conditionCel)
    {
        spec.Mandatory = "C";
        spec.ConditionCel = conditionCel;
        return this;
    }

    public QuestionSpecBuilder MandatoryFlag(string mandatory) { spec.Mandatory = mandatory; return this; }
    public QuestionSpecBuilder ConditionCel(string? conditionCel) { spec.ConditionCel = conditionCel; return this; }

    public QuestionSpecBuilder AddRule(string id, string ruleId, Action<QuestionRuleSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        spec.Validation ??= [];
        var rule = new QuestionRuleSpec
        {
            Id = id,
            RuleId = ruleId,
            Name = ruleId
        };
        configure(new QuestionRuleSpecBuilder(rule));
        spec.Validation.Add(rule);
        return this;
    }

    public QuestionSpecBuilder RemoveRule(string id)
    {
        spec.Validation?.RemoveAll(r => string.Equals(r.Id, id, StringComparison.Ordinal));
        return this;
    }

    public QuestionSpecBuilder ClearRules()
    {
        spec.Validation = null;
        return this;
    }
}

public sealed class QuestionRuleSpecBuilder(QuestionRuleSpec spec)
{
    public QuestionRuleSpecBuilder Name(string name) { spec.Name = name; return this; }
    public QuestionRuleSpecBuilder Type(string ruleType) { spec.RuleType = ruleType; return this; }
    public QuestionRuleSpecBuilder Trigger(string trigger) { spec.Trigger = trigger; return this; }
    public QuestionRuleSpecBuilder Severity(string severity) { spec.Severity = severity; return this; }
    public QuestionRuleSpecBuilder Cel(string cel) { spec.Cel = cel; return this; }
    public QuestionRuleSpecBuilder Message(string message) { spec.Message = message; return this; }
    public QuestionRuleSpecBuilder Active(bool active = true) { spec.Active = active; return this; }
    public QuestionRuleSpecBuilder Inactive() { spec.Active = false; return this; }

    public QuestionRuleSpecBuilder Parameter(string key, string value)
    {
        spec.Parameters ??= new Dictionary<string, string>(StringComparer.Ordinal);
        spec.Parameters[key] = value;
        return this;
    }
}

public sealed class ReferenceDataSpecBuilder(EdcReferenceDataSpec spec, ReferenceDataLinkSpec link)
{
    public ReferenceDataSpecBuilder WithFile(string file) { link.File = file; return this; }
    public ReferenceDataSpecBuilder WithContains(params string[] contains) { link.Contains = [.. contains]; return this; }
    public ReferenceDataSpecBuilder WithSha256Override(string? sha256) { link.Sha256Override = sha256; return this; }
    public ReferenceDataSpecBuilder WithContractId(string contractId) { spec.ContractId = contractId; return this; }
    public ReferenceDataSpecBuilder WithContractVersion(string contractVersion) { spec.ContractVersion = contractVersion; return this; }
    public ReferenceDataSpecBuilder WithCollectionId(string collectionId) { spec.CollectionId = collectionId; return this; }
    public ReferenceDataSpecBuilder WithSourceWorkbook(SourceWorkbookSpec? workbook) { spec.SourceWorkbook = workbook; return this; }

    public ReferenceDataSpecBuilder AddScheme(string id, string name)
    {
        spec.ElementCatalogue.Schemes.Add(new ElementSchemeSpec { Id = id, Name = name });
        return this;
    }

    public ReferenceDataSpecBuilder AddElement(
        string code,
        string? name = null,
        string? scheme = null,
        string? parent = null,
        bool inScope = true)
    {
        spec.ElementCatalogue.Elements.Add(new ElementCatalogueEntrySpec
        {
            Code = code,
            Name = name,
            Scheme = scheme,
            Parent = parent,
            InScope = inScope
        });
        return this;
    }

    public ReferenceDataSpecBuilder AddRefDataList(string id, Action<RefDataListSpecBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var list = new RefDataListSpec { Id = id, Name = id };
        configure(new RefDataListSpecBuilder(list));
        spec.RefDataLists.Add(list);
        return this;
    }
}
