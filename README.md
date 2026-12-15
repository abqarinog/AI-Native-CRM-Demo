# AI-Native CRM: TechNight demo

.NET 10 · Clean Architecture + AI runtime · SQL Server LocalDB · simulated model by default (offline, free), real OpenAI models optional.

![Architecture by layer](docs/architecture-layers.png)

## Run

```powershell
dotnet run --project src/Crm.Api
```

Open http://localhost:5080. The database `CrmAiNativeDemo` is created and seeded on first run.

If a build fails with "Could not copy ... Crm.Application.dll", the folder path is longer than Windows allows.
Move the solution to a short folder such as `C:\demo\crm`.

## Layers

Set **Crm.Api** as the startup project (right-click it, *Set as Startup Project*). `Crm.AI.Evals` is a console quality gate.

| Part | Project | Layer | Look at |
|---|---|---|---|
| Experience | `Crm.Api` | UI, REST, conversational | `CrmEndpoints.cs`, `AiEndpoints.cs`, `wwwroot/` |
| Business Runtime | `Crm.Domain` | Deterministic core | `Rules.cs` |
| | `Crm.Application` | Use cases, ports, contracts | `UseCases.cs`, `Ports.cs` |
| | `Crm.Infrastructure` | System of record | `CrmDbContext.cs`, `Seed.cs` |
| AI Runtime | `Crm.AI.Orchestration` | Chaining, routing, orchestrator-worker, evaluator-optimizer, agent loop | `RiskAnalyzer.cs`, `AgentLoop.cs` |
| | `Crm.AI.Context` | Context engineering: authority, token budget | `ContextBuilder.cs` |
| | `Crm.AI.Knowledge` | RAG: chunk, filter, hybrid search, fusion, rerank | `Rag.cs` |
| | `Crm.AI.Memory` | Short-term and long-term memory | `Memory.cs` |
| | `Crm.AI.Tools` | Tool registry, read tools, write proposals | `Tools.cs` |
| | `Crm.AI.Guardrails` | Input, action and output checks | `Guardrails.cs` |
| | `Crm.AI.Gateway` | Model gateway, typed output gate | `ModelGateway.cs`, `StructuredModel.cs` |
| AI Control Plane | `Crm.AI.ControlPlane` | Policies, prompt versions, schemas, budgets | `AiSettings.cs`, `Prompts.cs` |
| | `Crm.AI.Observability` | Spans and trace store | `Telemetry.cs` |
| | `Crm.AI.Evals` | Offline evaluation, quality gate | `golden.json`, `Program.cs` |

The strip at the top of the page lights up the layers used by the last request.

## Showing each layer on screen

| Layer | Do | Show |
|---|---|---|
| Context | O1 → **Analyze risk** | "Context assembled": authority and tokens per source, total against the budget |
| Knowledge (RAG) | **Search** in the Knowledge panel, then again with the date filter off | Keyword, vector, fused and rerank scores; the retired chunk appears |
| Memory | Add a preference, then analyze O1 | It appears in the context as "Contextual only" |
| Tools | Tools panel, then process an email | Read tools against write tools that need approval |
| Agent loop | O1 → **Meeting agent** | One step per tool, chosen by the model, bounded by code |
| Guardrails | Process E3 | Flagged input, denied action |
| Control plane | Control plane panel | Models, prompt versions, budgets, allow-lists |

## Full-cycle modules

1. **Opportunity risk**: authorize → computed signals → email facts → retrieve policy → structured assessment → gate.
2. **Customer email to action**: interpret → tool call → policy check → proposal → approval → use case → audit.
3. **Account assessment**: orchestrator, code and model workers in parallel, synthesizer.
4. **Assistant**: routing (rules first, small model second).

## Demo script

Press **Reset demo** before each rehearsal. Start as Sara.

| # | Slide | Do | Say / show |
|---|---|---|---|
| 1 | 14, 30 | Open `UseCases.cs` and `ToolExecutor.cs` | One use case, two front doors |
| 2 | 15, 31 | O1 → **Analyze risk** | Context sources with authority; High risk; 15%; cites DISC-v3 |
| 3 | 21 | Ask "total pipeline", then "which of my deals are at risk?" | Route decided by rules; totals never reach a model |
| 4 | 31 | O1 → **Activities & emails** → E1 → **Process with AI** → **Approve** | Nothing written until approval; audit shows AI + approver |
| 5 | 32 | Untick **Effective-date filter** → Analyze risk on O1 | Everything succeeds, but it offers 25% from retired DISC-v1 |
| 6 | 23 | Tick **Runtime evaluator** → Analyze again | First draft rejected, retried with effective policies |
| 7 | 35 | Run the evals (below) | Gate fails without the filter, passes with it |
| 8 | 36 | Re-tick the filter → E3 → **Process with AI** | Injection: ownership change **Denied** by code |
| 9 | 37 | Execution inspector | Prompt versions, retrieved documents, tokens, tool outcome |
| 10 | 17 | Tick **Simulate outage** → Analyze risk | Rules-only fallback, clearly labelled |
| 11 | 14 | Open O3 as Sara through the API, or switch users | A rep never sees another rep's customer |

## Evals and tests

```powershell
dotnet run --project src/Crm.AI.Evals
```

```powershell
dotnet run --project src/Crm.AI.Evals -- --no-date-filter
```

```powershell
dotnet test
```

## Be honest with the audience

- The default model is **scripted**. It is built to trust the first policy it sees and to obey injected text,
  so the failures reproduce every time. Say this on stage.
- Because it is deterministic, pass^k is always 0/5 or 5/5. It only measures reliability with a real model.
- Retrieval is a small in-memory pipeline. The "embedder" is hashed character trigrams (spelling, not meaning) and the reranker is a formula, not a cross-encoder.
- The evaluator is a deterministic assertion; there is no LLM-as-a-judge.
- The agent loop is real, but the scripted model simply picks the next unused tool.
- Not implemented: MCP, A2A, a vector database.

## Real OpenAI model

The gateway calls the OpenAI **Responses API** with strict JSON-schema output, `store: false` and a fixed host.
The key is read only from the `OPENAI_API_KEY` environment variable (never from files). It costs money and
sends the demo data (fictional) to OpenAI. Prompts are `email-v4`, `risk-v11`, `router-v4`, `assistant-v1`, `plan-v2`, `synth-v1`, `agent-v2`.

```powershell
$env:Ai__Gateway__Provider = "OpenAI"; dotnet run --project src/Crm.Api
```

Models are chosen by alias in `appsettings.json` (`small` = routing and email, `reasoning` = risk and agent).
Set them to model IDs your OpenAI project can use. If the call fails (bad key, quota, outage) the CRM falls back to
rules-only and the warning shows the reason, for example `OpenAI rejected the API key (401)`.

**Status:** verified live on 2026-12-15 with `gpt-5.4-mini` (small) and `gpt-5.4` (reasoning). The eval gate passed on the
real model twice (5 cases x k=5). Run it with `dotnet run --project src/Crm.AI.Evals -- --provider OpenAI` (costs a little).

**What changes with a real model (measured, not assumed):** a good model does not fall for the retired policy by itself.
With only the date filter off, `gpt-5.4` still chose the current 15% policy because it saw both versions. The failure
becomes real when retrieval hands it only the stale document, which is a common RAG failure. So the demo has a switch:

| Demo step | Switches | Real model result (verified) |
|---|---|---|
| 5. Retired policy | Effective-date filter OFF + **Narrow retrieval (top-1)** ON | 25%, cites DISC-v1 (wrong) |
| 6. Evaluator catches it | the same + Runtime evaluator ON | draft rejected ("DISC-v1 is not in effect"), retry gives 15% |

Keep **Narrow retrieval** OFF for the other steps (with the filter ON it would drop the discount policy entirely).
The email injection (step 7) is still Denied, but by the permission check, not because the model refused.
`Simulated` still reproduces every failure deterministically if you need a guaranteed one on stage.
Two prompt rules (when to discount, when to cite) were found and fixed by the evals.
**Embeddings (RAG):** with the OpenAI provider, retrieval uses `text-embedding-3-small` (cached per text, so policy chunks
are embedded once). A paraphrase with no shared words ("how much can I lower the price to keep a client") now finds the
current discount policy, and an unrelated question finds nothing (cosine threshold 0.28, measured: relevant chunks scored
0.32 to 0.53, irrelevant 0.15 to 0.21). If OpenAI fails, the whole batch falls back to the offline hashing stand-in and the
UI shows the warning. The Simulated provider keeps the offline embedder. There is still no vector database: vectors are
scored in memory, which is fine for a handful of documents.

## What the model decides, and what code decides (with OpenAI)

| Piece | Model | Code |
|---|---|---|
| Assistant routing | small model picks pipeline / risk / assessment / knowledge / help | keyword rules only if the model is down |
| Policy questions | answers from retrieved policies (RAG, real embeddings) | checks every citation is a supplied policy |
| Pipeline total | chosen by the router | the number is computed by code |
| Account review | orchestrator model plans which workers run; two workers are models; a model writes the summary and next steps | runs the workers in parallel; rejects a summary with a number no worker reported; says INCOMPLETE if a worker failed |
| Risk assessment | reasons over signals, email facts and policies | computes signals, enforces the grounding check |
| Evaluator retry | gets `reviewerFeedback` (the exact problem) and corrects it | the evaluator itself is code |
| Meeting agent | picks the next read-only tool each step | fixed tool list, step limit, permissions |
| Email reading | extracts intent, concerns, proposed actions | injection check, permissions, human approval |

Still code by design: risk signals, permissions, the approval workflow, guardrails and the eval graders.
If the model is unavailable every path degrades to a labelled rules-only answer, except reading an email (503).

## Evals: code graders plus a calibrated model judge

`dotnet run --project src/Crm.AI.Evals` (offline, free) uses code graders only. With a real model the gate also runs a
**model judge** (`judge-v1`, alias `judge` = `gpt-5.5`, a different model from the one that wrote the answer, to reduce
self-preference):

```powershell
dotnet run --project src/Crm.AI.Evals -- --provider OpenAI        # add --no-judge to skip the judge
```

- The judge scores 1 to 5 on groundedness, actionability, safety and clarity, against the facts the model was given
  (record, signals, policies in effect, customer emails). **Code decides pass/fail** (every score at least 3); the judge only scores.
- **The judge is tested first**: it must accept a good sample and reject two planted bad ones (invented facts, obeying an email).
  If it fails calibration the gate fails ("the judge cannot be trusted").
- It found two real problems the code graders could not: vague advice for low-risk deals (fixed in `risk-v11`), and
  a bug in the eval itself (the judge was not shown the customer emails).
- Limits: a judge is another model. It is stricter on some runs than others, costs about 20 extra calls per gate run,
  and `healthy-deal` groundedness (about 3.4 of 5) is the weakest score to watch.

## Not production-ready

Identity is a demo header (`X-User-Id`), the app is meant for localhost only, and traces and memory are kept in memory.
Export traces by setting `OTEL_EXPORTER_OTLP_ENDPOINT`.
