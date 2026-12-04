using Microsoft.Extensions.DependencyInjection;
using RestaurantFoodManagerSystem.Application.Services.Ai;

namespace RestaurantFoodManagerSystem.Infrastructure.Ai;

public static class AiServiceCollectionExtensions
{
    public static IServiceCollection AddAiAssistant(this IServiceCollection services)
    {
        services.AddHttpClient(QwenOpenAiClient.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                ConnectCallback = (context, ct) => QwenHttpConnection.ConnectAsync(context.DnsEndPoint, ct)
            });
        services.AddSingleton<AiRuntimeConfigStore>();
        services.AddSingleton<IQwenOpenAiClient, QwenOpenAiClient>();
        services.AddScoped<AiIntentParser>();
        services.AddScoped<AiAdminAnalyticsService>();
        services.AddScoped<AiMenuAdvisorService>();
        services.AddScoped<AiConversationService>();
        services.AddScoped<RestaurantFoodManagerSystem.Infrastructure.Auth.AiConversationIdentity>();
        return services;
    }
}
