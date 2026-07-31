# ADR 0001: In-process tool registry with a policy gate ahead of every mutating call

## Status

Accepted.

## Context

The agent needs tools that act on the backend: refund, plan change, escalation. The
obvious portfolio move would be to expose them over MCP from day one. But the risk this
project is about lives in a different place. The dangerous moment is not how a tool is
transported, it is the instant between "the model asked for an action" and "the action
ran". That instant needs a deterministic decision the model cannot skip.

## Decision

Tools are plain C# classes behind a small interface (`IAgentTool`), collected in an
in-process registry. Each tool declares `IsMutating`. The agent loop routes every
mutating call through the policy engine before execution. The engine returns allow,
require-approval or deny. Require-approval writes a pending action to a table and the
loop moves on. Deny returns the rule and reason to the model. There is no code path
from a tool call to a database write that skips this gate, and a malformed call
(unknown tool, broken JSON arguments) is answered and audited without ever reaching
policy or execution.

MCP stays out of this iteration. The registry interface is the seam where a transport
would plug in later, and my `openapi-mcp` repo already covers the tool-boundary
problem. This repo covers the other side: the agent that acts, and the human who
stands between it and anything irreversible.

## Consequences

- The whole loop runs offline and deterministic, so the eval and CI test the real
  policy engine and the real tools, not mocks.
- Policy rules are ordinary C# with unit tests, not prompt text. The model can be
  wrong, malicious or malformed and the worst outcome is a denied or queued action.
- Adding a transport later means implementing the registry over an MCP client. The
  gate stays where it is.
- Known limit, measured: the gate evaluates each action independently. Eval scenario
  lim-01 shows two refunds of 40.00 each slipping under a 50.00 per-action ceiling.
  The cumulative cap narrows this hole but does not close it. A per-run budget would,
  and that is future work, not a claim.
