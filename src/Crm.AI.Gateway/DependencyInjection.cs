using Microsoft.Extensions.DependencyInjection;

namespace Crm.AI.Gateway;

public static class GatewayModule
{
    public static IServiceCollection AddModelGateway(this IServiceCollection s, GatewayOptions options)
    {
        s.AddHttpClient("openai");
        return s.AddSingleton(options)
            .AddSingleton<IModelProvider, SimulatedProvider>()
            .AddSingleton<IModelProvider, OpenAiProvider>()
            .AddSingleton<OpenAiEmbeddingClient>()
            .AddSingleton<ModelGateway>();
    }
}
