namespace EstateDataCollection.Tests.Common.Builders.Contracts;

/// <summary>
/// Unindented 0-based YAML for the EDC Survey Envelope v1.1.0 ODCS <c>schema</c> section,
/// attached directly as a <see cref="YamlDotNet.RepresentationModel.YamlNode"/> by <see cref="OdcsYamlBuilder"/>.
/// </summary>
internal static class EdcEnvelopeV11Schema
{
    public const string Yaml = """
        - name: submission
          logicalType: object
          properties:
            - name: schemaVersion
              logicalType: string
              required: true
              logicalTypeOptions:
                pattern: "^\\d+\\.\\d+\\.\\d+$"
            - name: submissionId
              logicalType: string
              required: true
              primaryKey: true
              logicalTypeOptions:
                pattern: "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$"
            - name: collectionId
              logicalType: string
              required: true
              logicalTypeOptions:
                pattern: "^[A-Z0-9][A-Z0-9\\-]*$"
              quality:
                - id: STR-SUB-COLLECTION
                  name: STR-SUB-COLLECTION
                  description: "collectionId must match the contract's collection."
                  type: custom
                  engine: cel
                  implementation: "this.collectionId == contract.collection.id"
                  dimension: consistency
                  severity: error
            - name: contractId
              logicalType: string
              required: true
              logicalTypeOptions:
                maxLength: 128
            - name: contractVersion
              logicalType: string
              required: true
              logicalTypeOptions:
                maxLength: 32
            - name: rootEntityId
              logicalType: string
              required: true
              logicalTypeOptions:
                pattern: "^[A-Za-z0-9][A-Za-z0-9._:\\-]{0,127}$"
              quality:
                - id: STR-SUB-ROOT
                  name: STR-SUB-ROOT
                  description: "Exactly one root entity matching rootEntityId at rootLevel."
                  type: custom
                  engine: cel
                  implementation: "submission.entities.filter(e, !has(e.parentEntityId)).size() == 1 && entity(this.rootEntityId).levelCode == contract.rootLevel && !has(entity(this.rootEntityId).parentEntityId)"
                  dimension: consistency
                  severity: error
            - name: status
              logicalType: string
              required: true
              enum:
                - value: DRAFT
                - value: SUBMITTED
                - value: VALIDATED
                - value: REJECTED
                - value: ACCEPTED
            - name: createdAt
              logicalType: string
              required: true
              logicalTypeOptions:
                format: date-time
            - name: submittedAt
              logicalType: string
              logicalTypeOptions:
                format: date-time
            - name: submittedBy
              logicalType: object
              properties:
                - name: userId
                  logicalType: string
                  required: true
                  logicalTypeOptions:
                    maxLength: 128
                - name: role
                  logicalType: string
                  logicalTypeOptions:
                    maxLength: 64
                - name: organisation
                  logicalType: string
                  logicalTypeOptions:
                    maxLength: 128
            - name: entities
              logicalType: array
              required: true
              logicalTypeOptions:
                minItems: 1
              items:
                name: entity
                logicalType: object
                properties:
                  - name: entityId
                    logicalType: string
                    required: true
                    primaryKey: true
                    unique: true
                    logicalTypeOptions:
                      pattern: "^[A-Za-z0-9][A-Za-z0-9._:\\-]{0,127}$"
                    quality:
                      - id: STR-ENTITY-UNIQUE
                        name: STR-ENTITY-UNIQUE
                        description: "entityId must be unique within the submission."
                        type: custom
                        engine: cel
                        implementation: "submission.entities.filter(e, e.entityId == this.entityId).size() == 1"
                        severity: error
                  - name: levelCode
                    logicalType: string
                    required: true
                    logicalTypeOptions:
                      pattern: "^[A-Z][A-Z0-9_]*$"
                    quality:
                      - id: STR-ENTITY-LEVEL
                        name: STR-ENTITY-LEVEL
                        description: "levelCode must be declared in contract.locationLevels."
                        type: custom
                        engine: cel
                        implementation: "this.levelCode in contract.locationLevels.map(l, l.code)"
                        severity: error
                  - name: parentEntityId
                    logicalType: string
                    logicalTypeOptions:
                      pattern: "^[A-Za-z0-9][A-Za-z0-9._:\\-]{0,127}$"
                    quality:
                      - id: STR-ENTITY-PARENT
                        name: STR-ENTITY-PARENT
                        description: "parentEntityId must exist in submission.entities."
                        type: custom
                        engine: cel
                        implementation: "!has(this.parentEntityId) || submission.entities.exists(e, e.entityId == this.parentEntityId)"
                        severity: error
                      - id: STR-ENTITY-PARENT-LEVEL
                        name: STR-ENTITY-PARENT-LEVEL
                        description: "Parent entity level must be permitted for this level."
                        type: custom
                        engine: cel
                        implementation: "!has(this.parentEntityId) || entity(this.parentEntityId).levelCode in level(this.levelCode).parentLevels"
                        severity: error
                  - name: businessKey
                    logicalType: string
                    required: true
                    logicalTypeOptions:
                      maxLength: 200
                    quality:
                      - id: STR-ENTITY-KEY-UNIQUE
                        name: STR-ENTITY-KEY-UNIQUE
                        description: "businessKey must be unique within the submission."
                        type: custom
                        engine: cel
                        implementation: "submission.entities.filter(e, e.businessKey == this.businessKey).size() == 1"
                        severity: error
                  - name: reference
                    logicalType: object
                    properties:
                      - name: listId
                        logicalType: string
                        required: true
                        logicalTypeOptions:
                          pattern: "^[A-Z0-9_]+$"
                      - name: code
                        logicalType: string
                        required: true
                        logicalTypeOptions:
                          pattern: "^[A-Za-z0-9_\\-][A-Za-z0-9_.\\-/&+ ]{0,63}$"
                    quality:
                      - id: STR-ENTITY-REF-LIST
                        name: STR-ENTITY-REF-LIST
                        description: "reference.listId and code must match active values."
                        type: custom
                        engine: cel
                        implementation: "!has(this.reference) || (this.reference.listId in level(this.levelCode).typeLists && this.reference.code in active(this.reference.listId))"
                        severity: error
                  - name: tags
                    logicalType: array
                    items:
                      name: tag
                      logicalType: object
                      properties:
                        - name: listId
                          logicalType: string
                          required: true
                          logicalTypeOptions:
                            pattern: "^[A-Z0-9_]+$"
                        - name: code
                          logicalType: string
                          required: true
                          logicalTypeOptions:
                            pattern: "^[A-Za-z0-9_\\-][A-Za-z0-9_.\\-/&+ ]{0,63}$"
                    quality:
                      - id: STR-ENTITY-TAGS
                        name: STR-ENTITY-TAGS
                        description: "Multi-list entities require one active cascading tag per list."
                        type: custom
                        engine: cel
                        implementation: "level(this.levelCode).typeLists.size() <= 1 || (has(this.tags) && level(this.levelCode).typeLists.all(l, this.tags.filter(t, t.listId == l).size() == 1) && this.tags.all(t, t.code in active(t.listId)) && tagsCascade(this.tags))"
                        severity: error
                  - name: elementCode
                    logicalType: string
                    logicalTypeOptions:
                      maxLength: 64
                    quality:
                      - id: STR-ENTITY-ELEMENT
                        name: STR-ENTITY-ELEMENT
                        description: "elementCode is required when level requires an element."
                        type: custom
                        engine: cel
                        implementation: "!level(this.levelCode).elementRequired || this.levelCode == 'REPAIR_ITEM' || (has(this.elementCode) && this.elementCode in elementCatalogueCodes())"
                        severity: error
            - name: answerSets
              logicalType: array
              required: true
              items:
                name: answerSet
                logicalType: object
                properties:
                  - name: answerSetId
                    logicalType: string
                    required: true
                    unique: true
                    logicalTypeOptions:
                      pattern: "^[A-Za-z0-9][A-Za-z0-9._:\\-]{0,127}$"
                  - name: entityId
                    logicalType: string
                    required: true
                    logicalTypeOptions:
                      pattern: "^[A-Za-z0-9][A-Za-z0-9._:\\-]{0,127}$"
                    quality:
                      - id: STR-ANSWERSET-ENTITY
                        name: STR-ANSWERSET-ENTITY
                        description: "Answer set entityId must exist in entities."
                        type: custom
                        engine: cel
                        implementation: "submission.entities.exists(e, e.entityId == this.entityId)"
                        severity: error
                      - id: STR-ANSWERSET-LEVEL
                        name: STR-ANSWERSET-LEVEL
                        description: "Every answer placement must target the entity's level."
                        type: custom
                        engine: cel
                        implementation: "this.answers.all(a, question(a.placementId).targetLevel == entity(this.entityId).levelCode)"
                        severity: error
                  - name: sectionId
                    logicalType: string
                    required: true
                    logicalTypeOptions:
                      pattern: "^[A-Z0-9][A-Z0-9\\-]*$"
                    quality:
                      - id: STR-ANSWERSET-SECTION
                        name: STR-ANSWERSET-SECTION
                        description: "sectionId must exist in contract.sections."
                        type: custom
                        engine: cel
                        implementation: "this.sectionId in contract.sections.map(s, s.id)"
                        severity: error
                      - id: STR-ANSWERSET-UNIQUE
                        name: STR-ANSWERSET-UNIQUE
                        description: "One answer set per entity per section."
                        type: custom
                        engine: cel
                        implementation: "submission.answerSets.filter(s, s.entityId == this.entityId && s.sectionId == this.sectionId).size() == 1"
                        severity: error
                  - name: answers
                    logicalType: array
                    required: true
                    items:
                      name: answer
                      logicalType: object
                      properties:
                        - name: answerId
                          logicalType: string
                          required: true
                          unique: true
                          logicalTypeOptions:
                            pattern: "^[A-Za-z0-9][A-Za-z0-9._:\\-]{0,127}$"
                        - name: questionId
                          logicalType: string
                          required: true
                          logicalTypeOptions:
                            pattern: "^Q-[A-Z]*\\d+$"
                          quality:
                            - id: STR-ANSWER-QUESTION
                              name: STR-ANSWER-QUESTION
                              description: "questionId must exist in contract.questions."
                              type: custom
                              engine: cel
                              implementation: "contract.questions.exists(q, q.questionId == this.questionId)"
                              severity: error
                        - name: placementId
                          logicalType: string
                          required: true
                          logicalTypeOptions:
                            pattern: "^QP-[A-Z]*\\d+$"
                          quality:
                            - id: STR-ANSWER-PLACEMENT
                              name: STR-ANSWER-PLACEMENT
                              description: "placementId must match questionId and answerSet.sectionId."
                              type: custom
                              engine: cel
                              implementation: "question(this.placementId).questionId == this.questionId && question(this.placementId).sectionId == parent.sectionId"
                              severity: error
                            - id: STR-ANSWER-UNIQUE
                              name: STR-ANSWER-UNIQUE
                              description: "One answer per placement unless allowMultiple is true."
                              type: custom
                              engine: cel
                              implementation: "(has(question(this.placementId).allowMultiple) && question(this.placementId).allowMultiple) || parent.answers.filter(a, a.placementId == this.placementId).size() == 1"
                              severity: error
                        - name: valueText
                          logicalType: string
                          logicalTypeOptions:
                            maxLength: 10000
                        - name: valueInteger
                          logicalType: integer
                        - name: valueNumber
                          logicalType: number
                        - name: valueDate
                          logicalType: date
                          logicalTypeOptions:
                            format: yyyy-MM-dd
                        - name: valueBoolean
                          logicalType: boolean
                        - name: valueCode
                          logicalType: string
                          logicalTypeOptions:
                            pattern: "^[A-Za-z0-9_\\-][A-Za-z0-9_.\\-/&+ ]{0,63}$"
                        - name: valueCodes
                          logicalType: array
                          logicalTypeOptions:
                            minItems: 1
                            uniqueItems: true
                          items:
                            name: code
                            logicalType: string
                            logicalTypeOptions:
                              pattern: "^[A-Za-z0-9_\\-][A-Za-z0-9_.\\-/&+ ]{0,63}$"
                        - name: valueParts
                          logicalType: object
                          customProperties:
                            - property: additionalProperties
                              value: true
                        - name: valueReference
                          logicalType: string
                          logicalTypeOptions:
                            maxLength: 128
                        - name: valueEvidenceIds
                          logicalType: array
                          logicalTypeOptions:
                            minItems: 1
                            uniqueItems: true
                          items:
                            name: evidenceId
                            logicalType: string
                            logicalTypeOptions:
                              format: uuid
                              pattern: "^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$"
                        - name: isUnknown
                          logicalType: boolean
                      quality:
                        - id: STR-ANSWER-VALUE-TYPE
                          name: STR-ANSWER-VALUE-TYPE
                          description: "Exactly one value field matching answerType."
                          type: custom
                          engine: cel
                          implementation: "(has(this.isUnknown) && this.isUnknown) ? valueFields(this).size() == 0 : (valueFields(this).size() == 1 && valueFields(this)[0] == contract.envelope.answerValueField[question(this.placementId).answerType])"
                          severity: error
                        - id: STR-ANSWER-LIST
                          name: STR-ANSWER-LIST
                          description: "Select codes must belong to the active answerListId."
                          type: custom
                          engine: cel
                          implementation: "!(has(this.valueCode) || has(this.valueCodes)) || codes(has(this.valueCode) ? this.valueCode : this.valueCodes).all(c, c in active(question(this.placementId).answerListId))"
                          severity: error
                    quality:
                      - id: COLLECTION-RULES
                        name: COLLECTION-RULES
                        type: text
                        description: "Collection rules live in customProperties.questions[].validation."
                        severity: error
            - name: evidence
              logicalType: array
              items:
                name: evidenceItem
                logicalType: object
                properties:
                  - name: evidenceId
                    logicalType: string
                    required: true
                    primaryKey: true
                    unique: true
                    logicalTypeOptions:
                      format: uuid
                      pattern: "^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$"
                  - name: evidenceTag
                    logicalType: string
                    required: true
                    logicalTypeOptions:
                      maxLength: 64
                  - name: fileName
                    logicalType: string
                    required: true
                    logicalTypeOptions:
                      maxLength: 255
                  - name: mediaType
                    logicalType: string
                    required: true
                    logicalTypeOptions:
                      pattern: "^[a-z]+/[a-zA-Z0-9.+\\-]+$"
                  - name: sizeBytes
                    logicalType: integer
                    required: true
                    logicalTypeOptions:
                      minimum: 1
                  - name: checksumSha256
                    logicalType: string
                    required: true
                    logicalTypeOptions:
                      pattern: "^[a-f0-9]{64}$"
                  - name: storageUri
                    logicalType: string
                    required: true
                    logicalTypeOptions:
                      maxLength: 1024
                  - name: location
                    logicalType: object
                    properties:
                      - name: latitude
                        logicalType: number
                        required: true
                        logicalTypeOptions:
                          minimum: -90
                          maximum: 90
                      - name: longitude
                        logicalType: number
                        required: true
                        logicalTypeOptions:
                          minimum: -180
                          maximum: 180
                  - name: links
                    logicalType: array
                    required: true
                    logicalTypeOptions:
                      minItems: 1
                    items:
                      name: link
                      logicalType: object
                      properties:
                        - name: targetType
                          logicalType: string
                          required: true
                          enum:
                            - value: submission
                            - value: entity
                            - value: answerSet
                            - value: answer
                        - name: targetId
                          logicalType: string
                          required: true
                          logicalTypeOptions:
                            pattern: "^[A-Za-z0-9][A-Za-z0-9._:\\-]{0,127}$"
                        - name: questionId
                          logicalType: string
                          logicalTypeOptions:
                            pattern: "^Q-[A-Z]*\\d+$"
                      quality:
                        - id: STR-EVIDENCE-LINK
                          name: STR-EVIDENCE-LINK
                          description: "Evidence link target must exist in submission."
                          type: custom
                          engine: cel
                          implementation: "recordExists(this.targetType, this.targetId)"
                          severity: error
            - name: validationResults
              logicalType: array
              items:
                name: validationResult
                logicalType: object
                properties:
                  - name: ruleId
                    logicalType: string
                    required: true
                  - name: severity
                    logicalType: string
                    required: true
                  - name: targetType
                    logicalType: string
                    required: true
                  - name: targetId
                    logicalType: string
                    required: true
                  - name: message
                    logicalType: string
                    required: true
          customProperties:
            - property: additionalProperties
              value: false
        """;
}
