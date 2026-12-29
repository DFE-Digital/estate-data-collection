# Supporting DfE Survey Data Contracts on the EDC Platform

**Audience:** Product, Policy, Delivery, Data Governance, and Programme Stakeholders  
**Scope:** Non-CCD Survey v2.0, Non-CCD Pre-Survey, and future Core Condition Data (CCD) collections  
**Status:** Planning & Alignment

---

## Executive Summary

The Department for Education (DfE) Data & Proforma team has delivered the first formal **Data Contract** for the **Non-CCD Survey (v2.0)** — covering school context, ICT, energy, structural safety, critical safety, resilience, sustainability, works prioritisation, and structural elements.

Crucially, this contract uses a **single shared survey structure** designed to work across **Non-CCD**, **Pre-Survey**, and future **Core Condition Data (CCD)** collections.

Our plan prepares the **Estate Data Collection (EDC)** platform to:

1. **Automatically inspect every new data contract before it goes live**, catching errors and contradictions before they ever affect surveyors or responsible bodies.
2. **Validate school submissions automatically against ~600 built-in quality rules**, giving clear, staged feedback as surveyors draft and finalise returns.
3. **Keep security, identity, and audit records strictly platform-controlled**, so submitting organisations cannot accidentally or deliberately submit spoofed dates, statuses, or organisation details — while still delivering clean, compliant data into the **Common Data Environment (CDE)**.

Because we are building this around the **shared survey structure** rather than hardcoding Non-CCD rules, future collections and proforma updates can be onboarded with minimal effort.

---

## The End-to-End Journey

From the moment the proforma team exports a new survey contract to the moment a verified school return lands in the CDE, every step is automated and auditable:

```mermaid
flowchart LR
    S1["1. Proforma Team Exports Contract"] --> S2["2. Automated Contract Quality Gate"]
    S2 -- "Issues found" --> S3["Feedback Returned to Authors"]
    S2 -- "Passed" --> S4["3. Contract Published and Active"]
    S4 --> S5["4. Surveyor Drafts and Submits"]
    S5 --> S6["5. Platform Security Stamp and 600+ Checks"]
    S6 -- "Needs fixes" --> S7["Clear Field-Level Feedback"]
    S6 -- "All checks passed" --> S8["6. Verified Bundle Sent to CDE"]
```

---

## What We Are Delivering (5 Core Capabilities)

### 1. An Automated "Pre-Flight Check" for New Data Contracts

Before any new or updated survey contract is allowed to enter the platform, our **Contract Quality Gate** automatically inspects it from top to bottom.

This immediately proved its value when we ran our review against the first v2.0 Non-CCD pack. The gate will automatically catch issues like those we discovered manually:

| Issue Found in v2.0 Draft Pack | Real-World Impact if Missed | How the Gate Helps |
| :--- | :--- | :--- |
| **11 valid picklist answers** exceeded the contract's own 64-character length rule | Legitimate survey answers (e.g. specific heating or security deficiencies) would be wrongly rejected | Flags every oversized option automatically before release |
| **5 optional questions** accidentally inherited a "mandatory" rule | Surveyors would be forced to answer questions that don't apply to their school | Detects rule conflicts against the proforma's mandatory flags |
| **Conflicting character limits** (1,000 in guidance vs 750 in rule) | Surveyors could type 800 characters and hit an unexpected rejection | Cross-checks written limits against active validation rules |
| **Placeholder structural lists** still marked "TBC" while rules require real codes | Even completely valid pilot surveys would fail structural validation | Highlights unfinished reference catalogues up front |

Instead of discovering these problems after rollout, the proforma team gets a structured report in seconds.

---

### 2. One Reusable Validation Engine Across All Survey Collections

The Non-CCD contract contains **291 questions** and nearly **600 automated checks** spanning a school's full physical hierarchy:

```mermaid
flowchart TD
    E["School / Establishment (URN)"] --> S["Site (e.g. EFA1)"]
    E --> I["Safety / Priority Issue (e.g. SI01)"]
    S --> B["Block (e.g. EFAA)"]
    B --> F["Floor (e.g. Ground / Basement)"]
    S --> EL1["Site Structural Element"]
    B --> EL2["Block Structural Element"]
    F --> EL3["Floor Structural Element"]
```

Rather than writing custom code for Non-CCD questions, we are building a clean library of **reusable building-block checks** that understand how this shared survey structure works. For example:

- **Cross-building consistency:** *"If a site says Block EFAA has a Display Energy Certificate, confirm that an energy rating was actually entered on Block EFAA."*
- **Valid locations:** *"Every site or block referenced in a conservation-area or safety-issue answer must actually exist in that school's hierarchy."*
- **Date & freshness checks:** *"Any structural assessment date must be a real calendar date within the last 5 years and not in the future."*
- **Uniqueness across sections:** *"Equipment and meter IDs entered across multiple questions must never be duplicated."*

**Why this matters long-term:** When **Pre-Survey**, **Core Condition Data (CCD)**, or a v2.1 update arrives, the platform reads the new contract and applies its rules automatically — no bespoke rewrite per survey.

---

### 3. Helpful Two-Stage Feedback for Surveyors

Surveys are completed over time, not in a single sitting. Validation adapts to the stage the surveyor is at:

- **While saving drafts:** The platform runs immediate format, numeric range, and picklist checks (320+ rules) so typos are spotted early — **without** flooding the surveyor with "missing answer" errors for sections they haven't reached yet.
- **When submitting for final sign-off:** The full rule suite (all ~600 rules) runs — checking mandatory answers, conditional follow-ups, cross-building references, and evidence links — ensuring only complete, trustworthy returns reach the CDE.

---

### 4. Built-In Security & Anti-Tampering ("Platform-Owned vs Surveyor-Owned")

The data contract includes header fields (such as who submitted the return, when it was submitted, its status, and validation results) that overlap with information the EDC platform **already knows and verifies securely** from the login session.

Accepting those values blindly from an external Submitting Organisation (SO) would create avoidable risks — for example, backdating a submission to bypass a 5-year safety rule, marking a draft as `"ACCEPTED"`, or submitting under another organisation's name.

Our approach draws a strict, clear boundary:

| Information Type | Provided By | Platform Behaviour |
| :--- | :--- | :--- |
| **Survey answers, building hierarchy, surveyor notes & photos** | Submitting Organisation (SO) | Accepted and validated against the contract |
| **School URN authorisation** | Verified by EDC | Blocks any SO from submitting data for a school they are not authorised for |
| **Submission ID, contract version, collection ID** | **Stamped by EDC** | Filled in automatically; conflicting values rejected |
| **Submission status** (Draft vs Validated) | **Controlled by EDC** | Cannot be faked as "Accepted" by the caller |
| **Created & submitted timestamps** | **EDC server clock** | Prevents backdating to bypass date-window checks |
| **Submitting organisation & account (`submittedBy`)** | **Authenticated login identity** | Guarantees accurate accountability in audit logs and CDE |
| **Validation results & overrides** | **Generated by EDC only** | Client-supplied results are rejected |

**Result:** Submitting organisations don't have to manage session boilerplate, spoofing is prevented, and the final file delivered to the **CDE** still matches the official DfE contract 100%.

---

### 5. Protecting Platform Security & Operating Policies

Because the proforma team regenerates contract files automatically from Excel, platform operating rules (such as virus scanning, file size limits, access controls, and quality-gate strictness) should never rely on hand-editing generated contract files — otherwise the next export would wipe them out.

Instead, platform governance sits in cleanly separated layers:
- **Platform & Contract Group rules** always enforce security baselines (a survey contract can never disable virus scanning or structural checks).
- **Survey-specific settings** (such as permitted photo tags or school URN matching) are picked up automatically from the contract or configured cleanly alongside it without touching the generated file.

---

## How We Will Prove It Works

The DfE pack includes **29 official test scenarios** covering:
- **2 complete valid school returns** (minimal and full surveys), and
- **27 deliberately flawed returns** (wrong URN, unknown site/block references, future dates, duplicate safety issue IDs, invalid picklist values, missing conditional answers, and more).

We will automate all **29 scenarios** alongside our contract-gate tests so that every change is continuously verified against the exact outcomes expected by the proforma team before going live.

---

## Delivery Roadmap

Work is broken into **6 incremental stages**, allowing early review and testing at each step:

| Stage | Focus | Visible Outcome |
| :--- | :--- | :--- |
| **Stage 1** | **Contract Reading & Packaging** | EDC accurately reads the full Non-CCD contract, companion reference catalogues, and policy settings without losing detail. |
| **Stage 2** | **Pre-Ingestion Contract Quality Gate** | Automated health check catches all known contract/generator issues before a contract can be published, accessible via API, CI, and Admin Portal. |
| **Stage 3** | **Reusable Rule Building Blocks** | Core building-block functions and structural integrity checks run cleanly across the school hierarchy. |
| **Stage 4** | **Full Question & Section Rule Engine** | All ~600 survey rules execute per school, site, block, floor, element, and safety issue — split cleanly between Draft and Final Submission. |
| **Stage 5** | **Security Stamping, School URN & Lifecycle** | Platform-stamped headers, anti-spoofing, root-school URN extraction, organisation access checks, draft saving, and evidence integration. |
| **Stage 6** | **End-to-End Verification (29 Scenarios)** | All 29 official DfE test cases pass automatically end-to-end, confirming CDE bundle readiness. |

---

## Feedback Already Shared for the Data Contract Team

Alongside this plan, we have compiled a constructive feedback note for the DfE contract authors covering:
- The **11 oversized picklist codes** and **placeholder structural lists** that would block valid returns today.
- **5 optional questions** inadvertently marked mandatory and a **750 vs 1,000 character** wording mismatch.
- Adding an explicit **"exclusive choice"** flag (e.g. *"None of the above"*) so apps and the API never disagree.
- Clarifying which top-level header fields are **platform-managed** (stamped by EDC) vs supplied by survey apps.

---

## Three Decisions Needed to Finalise the Plan

Before implementation begins, we would appreciate agreement on three practical operational choices:

1. **Contract Quality Gate strictness for known "work-in-progress" items**
   - *Option A (Recommended for pilot):* Flag unresolved placeholder lists and minor rule conflicts as **Warnings** — blocking automatic rollout until an operator explicitly reviews and signs off.
   - *Option B (Strict):* Treat them as **Hard Errors**, blocking ingestion completely until the proforma team fixes and re-exports the contract.

2. **How survey apps will save drafts**
   - *Option A:* Apps send the **complete survey snapshot** on each draft save (simplest; matches current platform behaviour).
   - *Option B:* Apps can save **one section at a time**, and EDC merges updated buildings/answers cleanly into the existing draft without overwriting other sections.

3. **How photos and documents connect to EDC's virus-scanned file store**
   - *Option A (Recommended for production security):* Every photo/document referenced in a submission is cross-checked against files uploaded through EDC's virus-scanning pipeline (verifying file ID, checksum, and "clean" status).
   - *Option B (Faster pilot option):* Accept external file references in the survey manifest initially, and tighten to full virus-scan cross-checking once survey apps adopt EDC's upload flow.
