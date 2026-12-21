using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProofCMS.Hosting;
using ProofCMS.Worker;

// Worker host: drains the outbox (search indexing), runs agent review and scheduled publishes, and cleans up.
var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.UseLegacyLiteCmsSettings();
builder.Services.AddProofCms(builder.Configuration);
builder.Services.AddHostedService<OutboxWorker>();
builder.Services.AddHostedService<ScheduleWorker>();
builder.Services.AddHostedService<AiJobWorker>();
builder.Services.AddHostedService<EmbeddingWorker>();
// Agent review: AI agents score submitted drafts; passing ones auto-approve and publish.
builder.Services.AddHostedService<ReviewWorker>();
builder.Services.AddHostedService<AuthHousekeepingWorker>();
// Webhooks: signed, retried, SSRF-guarded deliveries.
var allowLocalWebhooks = string.Equals(builder.Configuration["ProofCMS:Webhooks:AllowLocalHttp"], "true", StringComparison.OrdinalIgnoreCase);
builder.Services.AddSingleton<ProofCMS.Services.Webhooks.IWebhookSender>(_ => new SafeWebhookSender(allowLocalWebhooks));
builder.Services.AddSingleton(sp => new ProofCMS.Services.Webhooks.WebhookDispatcher(sp.GetRequiredService<ProofCMS.Repository.IStore>(),
    sp.GetRequiredService<ProofCMS.Core.IClock>(), sp.GetRequiredService<ProofCMS.Services.Auth.ISecretProtector>(),
    sp.GetRequiredService<ProofCMS.Services.Webhooks.IWebhookSender>(), allowLocalWebhooks));
builder.Services.AddHostedService<WebhookWorker>();
// Proof records for versions that went live without one.
builder.Services.AddSingleton<ProofCMS.Services.Proof.ProofBackfill>();
builder.Services.AddHostedService<ProofBackfillWorker>();
await builder.Build().RunAsync();
