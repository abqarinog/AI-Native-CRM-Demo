# AI-Native CRM: TechNight demo

.NET 10 · Clean Architecture + AI runtime · SQL Server LocalDB · simulated model by default (offline, free), real OpenAI models optional.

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

```powershell
$env:Ai__Gateway__Provider = "OpenAI"; dotnet run --project src/Crm.Api
```
