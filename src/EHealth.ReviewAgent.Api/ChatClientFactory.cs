using System.ClientModel;
using Anthropic;
using Microsoft.Extensions.AI;
using OpenAI;

namespace EHealth.ReviewAgent;

// The one place that knows the providers. The agent sees only IChatClient, so changing the provider is a
// change of configuration, not of code.
public static class ChatClientFactory
{
    public const string OpenRouterUrl = "https://openrouter.ai/api/v1";
    public const string DefaultAnthropicModel = "claude-opus-5-5";

    public static IChatClient Create(AgentOptions options)
    {
        var provider = options.Provider.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(options.ApiKey))
            throw new InvalidOperationException($"Agent:ApiKey is not set for the provider '{provider}'");

        switch (provider)
        {
            case "openrouter":
            case "openai":
            {
                var model = options.Model ?? throw new InvalidOperationException($"Agent:Model is not set for the provider '{provider}'");
                var clientOptions = new OpenAIClientOptions();
                var url = options.BaseUrl ?? (provider == "openrouter" ? OpenRouterUrl : null);
                if (url is not null) clientOptions.Endpoint = new Uri(url);
                return new OpenAIClient(new ApiKeyCredential(options.ApiKey), clientOptions)
                    .GetChatClient(model)
                    .AsIChatClient();
            }
            case "anthropic":
            {
                var client = options.BaseUrl is null
                    ? new AnthropicClient { ApiKey = options.ApiKey }
                    : new AnthropicClient { ApiKey = options.ApiKey, BaseUrl = options.BaseUrl };
                return client.AsIChatClient(options.Model ?? DefaultAnthropicModel, options.MaxOutputTokens);
            }
            default:
                throw new InvalidOperationException($"Agent:Provider '{options.Provider}' is not one of openrouter, openai, anthropic");
        }
    }

    // The model a review runs on, as recorded with its result.
    public static string ModelOf(AgentOptions options) =>
        options.Model ?? (options.Provider.Equals("anthropic", StringComparison.OrdinalIgnoreCase) ? DefaultAnthropicModel : "(not set)");
}
