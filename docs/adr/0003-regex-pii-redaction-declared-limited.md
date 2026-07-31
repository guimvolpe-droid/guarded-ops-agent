# ADR 0003: Regex PII redaction, declared limited

## Status

Accepted, with a measured failure shipped in the eval.

## Context

The user message crosses a trust boundary twice: it goes to an LLM provider and it is
stored in the run record. Both copies should carry as little PII as possible. Proper
PII detection is a product in itself (NER models, locale-specific validators,
context). This project needs the boundary to exist and to be honest about its width.

## Decision

`PiiRedactor` applies four regexes to the inbound message before anything else sees
it: well-formed emails, card-shaped digit runs, BR CPF, and phone numbers. The raw
message is never stored and never sent to an adapter. That is the entire mechanism.

What it does not catch is documented and tested, not hidden:

- Obfuscated forms. "bruno dot braga at example dot test" passes straight through.
  Eval scenario lim-02 fails on exactly this and the unit test pins the miss.
- Free text PII. Names, addresses and anything without a strong shape.
- Model echo. The agent's own tool-call arguments can restate PII into the audit log,
  as lim-02 also shows in the escalation reason.

## Consequences

- The redaction is deterministic, fast, dependency-free and easy to reason about.
- The README reports the redaction as a partial control, because that is what it is.
  The honest fix for real deployments is a dedicated PII service on this same seam,
  plus redaction at the audit-write path, and the seam is one function.
