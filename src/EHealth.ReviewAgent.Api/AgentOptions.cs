namespace EHealth.ReviewAgent;

// The review agent, configured in the section "Agent". The profiles (provider, model, limits) are in profiles.json,
// part of the agent's code; the keys of the providers only in the environment (Agent__ApiKeys__<provider>), and
// the sources and the client keys in the environment of the deployment. Any value of profiles.json can be
// overridden from the environment too, e.g. Agent__Profiles__openrouter-free__Model.
// Whether a hospital has its prescriptions reviewed is the hospital's own setting, not the agent's.
public sealed class AgentOptions
{
    public const string Section = "Agent";

    // The profile a review runs on when the request names none.
    public string DefaultProfile { get; set; } = "";

    // The profiles by name. The name is given back with every review, so that a result can be traced to its settings.
    public Dictionary<string, AgentProfile> Profiles { get; set; } = [];

    // The key of each provider: openrouter, openai, anthropic → key. One key per provider, whatever the profiles.
    public Dictionary<string, string> ApiKeys { get; set; } = [];

    // The sources the agent may ask for records: source id (the custodian id) → base URL of the source.
    public Dictionary<string, string> Sources { get; set; } = [];
}

// One way of running the agent: the model and the limits of a review.
public sealed class AgentProfile
{
    // The model provider: openrouter, openai or anthropic. OpenRouter and OpenAI share one wire protocol
    // (chat completions); they differ only in the endpoint.
    public string Provider { get; set; } = "openrouter";

    // The model id as the provider names it. Required, except for anthropic (default claude-opus-5-5).
    public string? Model { get; set; }

    // Overrides the provider's endpoint (e.g. a proxy). Default: the provider's own.
    public string? BaseUrl { get; set; }

    public int MaxOutputTokens { get; set; } = 8192;

    // Model calls per review; a review that does not finish within them ends without a result.
    public int MaxSteps { get; set; } = 20;
}
