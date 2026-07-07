using System.ClientModel;
using Anthropic;
using Equibles.AgentQL.Configuration;
using Equibles.AgentQL.EntityFrameworkCore.Extensions;
using Equibles.AgentQL.MicrosoftAI.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using OpenAI;

namespace Equibles.AgentQL.MicrosoftAI.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddAgentQLChat<TContext>(
        this IServiceCollection services,
        Action<AgentQLOptions> configureAgentQL = null,
        Action<AgentQLChatOptions> configureChat = null,
        Action<AgentQLSelfCorrectionOptions> configureSelfCorrection = null
    )
        where TContext : DbContext
    {
        services.AddAgentQL<TContext>(configureAgentQL);

        var chatOptions = new AgentQLChatOptions();
        configureChat?.Invoke(chatOptions);
        services.AddSingleton(chatOptions);

        var selfCorrectionOptions = new AgentQLSelfCorrectionOptions();
        configureSelfCorrection?.Invoke(selfCorrectionOptions);

        services.AddScoped<AgentQLPlugin>();

        services.AddSingleton<IChatClient>(sp =>
        {
            var options = sp.GetRequiredService<AgentQLChatOptions>();
            IChatClient innerClient = options.Provider switch
            {
                AiProvider.OpenAI => CreateOpenAIClient(options),
                AiProvider.Ollama => CreateOpenAIClient(options),
                AiProvider.Anthropic => CreateAnthropicClient(options),
                _ => throw new ArgumentOutOfRangeException(nameof(options.Provider)),
            };

            // Self-correction is added before function invocation so it ends up
            // the outer wrapper around the whole tool loop (see
            // ChatClientBuilderExtensions.UseAgentQLSelfCorrection).
            // ConfigureOptions fills MaxOutputTokens only when the caller's
            // per-request ChatOptions left it unset.
            return new ChatClientBuilder(innerClient)
                .ConfigureOptions(chat => chat.MaxOutputTokens ??= options.MaxOutputTokens)
                .UseAgentQLSelfCorrection(selfCorrectionOptions)
                .UseFunctionInvocation()
                .Build();
        });

        return services;
    }

    private static IChatClient CreateOpenAIClient(AgentQLChatOptions options)
    {
        var credential = new ApiKeyCredential(options.ApiKey);
        var clientOptions = new OpenAIClientOptions { Endpoint = new Uri(options.GetEndpoint()) };
        var client = new OpenAIClient(credential, clientOptions);

        return client.GetChatClient(options.ModelName).AsIChatClient();
    }

    private static IChatClient CreateAnthropicClient(AgentQLChatOptions options)
    {
        // Only override BaseUrl when explicitly configured — the SDK's own
        // default base address differs from GetEndpoint()'s OpenAI-style
        // default, so falling back to GetEndpoint() here would break the
        // out-of-the-box Anthropic setup.
        var client = string.IsNullOrEmpty(options.Endpoint)
            ? new AnthropicClient { ApiKey = options.ApiKey }
            : new AnthropicClient { ApiKey = options.ApiKey, BaseUrl = options.Endpoint };

        return client.AsIChatClient(options.ModelName);
    }
}
