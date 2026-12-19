---
name: check-proof-records
description: Answer why a page is live from its signed proof record, check that records haven't been changed, and find records for an audit.
---
# Check proof records

An Auditor's access is read-only: proof records and the site's audit log. Never suggest changing or removing a record.

## Why is this page live?
1. `get_proof` with the page (its address or id), a record number such as `PR-0042`, or a version id.
2. Answer in this order, in plain words: the summary line (published on its own under a rule, or approved by people and how
   they confirmed), what went live (page, version, when), what it was asked to do (the brief), who or what wrote it
   (people and AI clients), each claim and what backed it (`key_fact`, `source` with its quote, `general_knowledge`, or
   `not_traced`), and the review's scores against their thresholds.
3. Say whether the record verifies (`integrity.verified`), and list later records about it (unpublished, spot checks).
   A record marked rebuilt was built later from stored history, so say so.

## Is the record set intact?
- `verify_proof` with the site checks every record's hash, signature and link to the record before it; with `record` it checks one.
- If anything fails, name each record and the problem exactly as returned. Don't guess at a cause.
- The public keys are at `/.well-known/proofcms-proof-keys`, so a record can be checked without ProofCMS:
  its hash is SHA-256 of the stored text, and the ES256 signature covers the same text.

## Find records
- `list_proofs` filters by kind (published, rolled_back, unpublished, spot_check), approval (auto or people), page and dates.
  Page through with `before`.
- `audit_log` (site) shows every action by people, AI agents and ProofCMS itself.
