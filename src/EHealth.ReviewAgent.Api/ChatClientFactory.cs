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

    public static IChatClient Create(AgentProfile options, IReadOnlyDictionary<string, string> apiKeys)
    {
        var provider = options.Provider.Trim().ToLowerInvariant();
        if (!apiKeys.TryGetValue(provider, out var apiKey) || string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException($"Agent:ApiKeys:{provider} is not set");

        switch (provider)
        {
            case "openrouter":
            case "openai":
            {
                var model = options.Model ?? throw new InvalidOperationException($"The profile sets no model for the provider '{provider}'");
                var clientOptions = new OpenAIClientOptions();
                var url = options.BaseUrl ?? (provider == "openrouter" ? OpenRouterUrl : null);
                if (url is not null) clientOptions.Endpoint = new Uri(url);
                return new OpenAIClient(new ApiKeyCredential(apiKey), clientOptions)
                    .GetChatClient(model)
                    .AsIChatClient();
            }
            case "anthropic":
            {
                var client = options.BaseUrl is null
                    ? new AnthropicClient { ApiKey = apiKey }
                    : new AnthropicClient { ApiKey = apiKey, BaseUrl = options.BaseUrl };
                return client.AsIChatClient(options.Model ?? DefaultAnthropicModel, options.MaxOutputTokens);
            }
            default:
                throw new InvalidOperationException($"The provider '{options.Provider}' is not one of openrouter, openai, anthropic");
        }
    }

    // The model a review runs on, as recorded with its result.
    public static string ModelOf(AgentProfile options) =>
        options.Model ?? (options.Provider.Equals("anthropic", StringComparison.OrdinalIgnoreCase) ? DefaultAnthropicModel : "(not set)");
}
