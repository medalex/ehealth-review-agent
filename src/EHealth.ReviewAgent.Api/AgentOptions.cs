namespace EHealth.ReviewAgent;

// The review agent, configured in the section "Agent" (environment: Agent__Provider, Agent__Model, ...).
// Whether a hospital has its prescriptions reviewed is the hospital's own setting, not the agent's.
public sealed class AgentOptions
{
    public const string Section = "Agent";

    // The model provider: openrouter, openai or anthropic. OpenRouter and OpenAI share one wire protocol
    // (chat completions); they differ only in the endpoint.
    public string Provider { get; set; } = "openrouter";

    // The model id as the provider names it. Required, except for anthropic (default claude-opus-5-5).
    public string? Model { get; set; }

    public string? ApiKey { get; set; }

    // Overrides the provider's endpoint (e.g. a proxy). Default: the provider's own.
    public string? BaseUrl { get; set; }

    public int MaxOutputTokens { get; set; } = 8192;

    // Model calls per review; a review that does not finish within them ends without a result.
    public int MaxSteps { get; set; } = 20;

    // What get_records tells the agent (see Condition). C1: the state of each source and its reason.
    public Condition Condition { get; set; } = Condition.C1;

    // The sources the agent may ask for records: source id (the custodian id) → base URL of the source.
    public Dictionary<string, string> Sources { get; set; } = [];
}
