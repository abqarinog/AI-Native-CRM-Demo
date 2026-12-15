namespace Crm.AI.ControlPlane;

/// <summary>CONTROL PLANE: decides how AI may behave. The execution layers only read it.</summary>
public sealed class AiSettings
{
    // Knowledge
    public bool FilterByEffectiveDate { get; set; } = true;   // OFF shows "everything green, still wrong"
    public int RetrievalTopK { get; set; } = 3;
    /// <summary>Real embeddings only: minimum cosine similarity for a chunk with no shared keyword to become a candidate.</summary>
    public double SemanticMinScore { get; set; } = 0.28;
    // Context
    public int MaxContextTokens { get; set; } = 1500;
    // Orchestration budgets
    public int MaxToolCalls { get; set; } = 3;
    public int MaxRetries { get; set; } = 1;
    public int MaxAgentSteps { get; set; } = 6;
    // Guardrails and evaluation
    public bool RuntimeGroundingCheck { get; set; }           // ON shows evaluator-optimizer
    public string[] EmailTools { get; set; } = ["create_follow_up", "change_owner"];
    public string[] AgentTools { get; set; } = ["get_opportunity", "get_activities", "search_knowledge", "recall_memory"];  // read only
}
