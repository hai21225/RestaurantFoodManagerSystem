using System.Text.Json;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RestaurantFoodManagerSystem.Application.DTO.Ai;
using RestaurantFoodManagerSystem.Infrastructure.Ai;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

public sealed class ControlledQwen : IQwenOpenAiClient
{
    public bool Hold { get; set; }
    public ConcurrentQueue<IReadOnlyList<QwenChatMessage>> Captured { get; } = new();
    public SemaphoreSlim Entered { get; } = new(0);
    public ConcurrentQueue<TaskCompletionSource> Pending { get; } = new();

    public async Task<QwenChatResult> ChatAsync(IReadOnlyList<QwenChatMessage> messages,
        double temperature = 0.2, int maxTokens = 900, CancellationToken ct = default)
    {
        if (Hold)
        {
            Captured.Enqueue(messages);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Pending.Enqueue(gate);
            Entered.Release();
            await gate.Task.WaitAsync(ct);
        }
        using var prompt = JsonDocument.Parse(messages.Last().Content);
        var sizeId = prompt.RootElement.GetProperty("catalog")[0].GetProperty("sizeId").GetInt32();
        return new(true, JsonSerializer.Serialize(new { recommendations = new[] { new { sizeId, reason = "Phù hợp yêu cầu hiện tại." } } }), "controlled-test-model", 0);
    }

    public Task<QwenChatResult> StreamChatAsync(IReadOnlyList<QwenChatMessage> messages,
        Func<string, ValueTask> onDelta, Func<string, ValueTask>? onStatus = null,
        double temperature = 0.2, int maxTokens = 900, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<QwenPingResult> PingAndListModelsAsync(string? candidateBaseUrl = null,
        string? candidateApiKey = null, CancellationToken ct = default) => throw new NotSupportedException();
}

public sealed class ConcurrentAiApiFactory : RestaurantApiFactory
{
    public ControlledQwen Qwen { get; } = new();
    public ConcurrentAiApiFactory() : base(enforce: true) { }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Ai:RuntimeConfigPath", "memory");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IQwenOpenAiClient>();
            services.AddSingleton<IQwenOpenAiClient>(Qwen);
        });
    }
}

public sealed class AiConversationConcurrencyTests(ConcurrentAiApiFactory factory) : IClassFixture<ConcurrentAiApiFactory>
{
    private async Task<(HttpClient Client, Guid Id)> GuestAsync()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/ai/guest-session", new { })).StatusCode);
        var created = await client.PostAsJsonAsync("/api/ai/conversations", new { type = "MenuConsult" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        return (client, (await created.Content.ReadFromJsonAsync<AiConversationSummary>())!.Id);
    }

    [Fact]
    public async Task IndependentGuestsCanGenerateConcurrentlyWithoutMixingHistoryWhileSameConversationRejectsOverlap()
    {
        var (a, aId) = await GuestAsync(); using var firstClient = a;
        var (b, bId) = await GuestAsync(); using var secondClient = b;
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsJsonAsync("/api/ai/menu/consult", new
            { conversationId = aId, clientRequestId = Guid.NewGuid(), prompt = "MARKER_A, 4 người không ăn bò, 300k" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.PostAsJsonAsync("/api/ai/menu/consult", new
            { conversationId = bId, clientRequestId = Guid.NewGuid(), prompt = "MARKER_B, 2 người, 150k" })).StatusCode);

        factory.Qwen.Hold = true;
        var aRequest = a.PostAsJsonAsync("/api/ai/menu/consult", new
            { conversationId = aId, clientRequestId = Guid.NewGuid(), prompt = "Giữ nguyên kiêng khem và ngân sách, đổi món" });
        Task<HttpResponseMessage>? bRequest = null;
        try
        {
            Assert.True(await factory.Qwen.Entered.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsJsonAsync("/api/ai/menu/consult", new
                { conversationId = aId, clientRequestId = Guid.NewGuid(), prompt = "Gửi chồng" })).StatusCode);
            bRequest = b.PostAsJsonAsync("/api/ai/menu/consult", new
                { conversationId = bId, clientRequestId = Guid.NewGuid(), prompt = "Đổi thực đơn" });
            Assert.True(await factory.Qwen.Entered.WaitAsync(TimeSpan.FromSeconds(10)));

            var captured = factory.Qwen.Captured.ToArray();
            Assert.Equal(2, captured.Length);
            Assert.Contains(captured[0], x => x.Content.Contains("MARKER_A"));
            Assert.DoesNotContain(captured[0], x => x.Content.Contains("MARKER_B"));
            Assert.Contains(captured[1], x => x.Content.Contains("MARKER_B"));
            Assert.DoesNotContain(captured[1], x => x.Content.Contains("MARKER_A"));

            Assert.True(factory.Qwen.Pending.TryDequeue(out var first)); first!.SetResult();
            var aResponse = await aRequest;
            Assert.Equal(HttpStatusCode.OK, aResponse.StatusCode);
            var aResult = await aResponse.Content.ReadFromJsonAsync<MenuConsultResponse>();
            Assert.Equal(4, aResult!.ResolvedPartySize); Assert.Contains("bo", aResult.AppliedExclusions);
            Assert.True(factory.Qwen.Pending.TryDequeue(out var second)); second!.SetResult();
            var bResponse = await bRequest;
            Assert.Equal(HttpStatusCode.OK, bResponse.StatusCode);
            var bResult = await bResponse.Content.ReadFromJsonAsync<MenuConsultResponse>();
            Assert.Equal(2, bResult!.ResolvedPartySize); Assert.Empty(bResult.AppliedExclusions);
        }
        finally
        {
            factory.Qwen.Hold = false;
            while (factory.Qwen.Pending.TryDequeue(out var gate)) gate.TrySetResult();
            await aRequest;
            if (bRequest != null) await bRequest;
        }
    }
}
