# ADR 0002: Approval is a table and a page, not a workflow engine

## Status

Accepted.

## Context

Human-in-the-loop needs the pending action to survive a restart and to block until a
person decides. Azure Durable Functions or a workflow engine could hold the agent run
open until the approval arrives. That buys resumable conversations at the cost of a
much bigger moving surface, and it hides the one thing this project wants to show
plainly: where exactly the human sits in the loop.

## Decision

A `PendingActions` table plus one server-rendered page. When policy says
require-approval, the loop stores the tool call (name, arguments, rule, reason),
tells the model the action is queued, and finishes the conversation honestly with
"a human will review this". Approval executes the stored call at decision time under
the approver's identity. Rejection records a mandatory reason. Both write to the
append-only audit log.

Two consequences of executing at approval time are handled explicitly:

1. Facts can change while an action waits. Approval therefore re-runs the policy
   engine first, and a hard deny at approval time auto-rejects the action even though
   a human clicked approve. A human can approve a judgment call, not override a rule.
2. The original conversation is over by the time the decision lands. The agent does
   not resume it. The customer gets the outcome through whatever channel the host app
   uses. For a support desk that is the normal shape anyway.

## Consequences

- The whole approval flow is inspectable with a SQLite browser and testable with
  xUnit over real HTTP. No orchestrator, no timers, no replay semantics.
- Double decisions are prevented by a conditional update. An action only leaves the
  pending state while it is still pending, so two concurrent approvals execute it at
  most once and the second decision gets a 409. A test runs two approvals in
  parallel to pin that.
- If a future version needs the agent to resume the conversation after approval,
  that is a new feature on top of the same table, not a rewrite.
