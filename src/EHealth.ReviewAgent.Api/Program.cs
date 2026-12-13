using EHealth.ReviewAgent;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);
// The profiles of the agent; the environment, added again after them, overrides any of their values.
builder.Configuration.AddJsonFile("profiles.json", optional: false).AddEnvironmentVariables();

builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection(AgentOptions.Section));
builder.Services.AddSingleton(ClientKeys.FromConfig(builder.Configuration));
// Every request of the agent to MFSSIA and to the sources is reported into the log of its review (ReviewHttpLog).
builder.Services.AddTransient<ReviewHttpLog>();
builder.Services.AddHttpClient("mfssia", c =>
{
    c.BaseAddress = new Uri((builder.Configuration["MfssiaUrl"] ?? MfssiaClient.DefaultBaseUrl).TrimEnd('/') + "/");
    c.Timeout = TimeSpan.FromSeconds(120);
}).AddHttpMessageHandler<ReviewHttpLog>();
builder.Services.AddHttpClient("sources").AddHttpMessageHandler<ReviewHttpLog>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "eHealth Review Agent", Version = "v1" });
    // The Authorize button: the key of the calling organization.
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        Description = "The key of the calling organization (Clients__<organization id>).",
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = [],
    });
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Review Agent v1"));
ReviewEndpoints.Map(app);

// Liveness for the demo monitor: open, says only that the service answers.
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).WithTags("Health");

app.Run();
