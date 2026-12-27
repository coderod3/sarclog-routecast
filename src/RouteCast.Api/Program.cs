using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using RouteCast.Api.Accounts;
using RouteCast.Api.Data;
using RouteCast.Api.Data.Config;
using RouteCast.Api.Hosting;
using RouteCast.Api.Planning;
using RouteCast.Api.Providers;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
if (builder.Environment.IsDevelopment())
    config.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false).AddEnvironmentVariables();
RequiredSettings.Validate(config, builder.Environment);

builder.Services.AddMemoryCache();
builder.Services.AddResponseCompression(options => options.EnableForHttps = true);
builder.Services.AddDatabaseConfiguration(config);
builder.Services.AddRouteCastPasswords();
builder.Services.AddRegistry(config);
builder.Services.AddProviders(config);
var scheduled = builder.AddScheduler();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(config.GetSection("Cors:Origins").Get<string[]>() ?? []).AllowAnyMethod().AllowAnyHeader()));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "RouteCast API", Version = "v1" });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] });
});

var app = builder.Build();
if (config.GetValue("Database:Migrate", app.Environment.IsDevelopment()))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<RouteCastDbContext>().Database.MigrateAsync();
}
if (scheduled) app.RegisterJobs();

if (app.Environment.IsDevelopment()) app.UseSwagger().UseSwaggerUI();
else
{
    app.UseForwardedHeaders();
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseResponseCompression();
app.UseCors();
app.UseRegistryGuard();
app.UseAuthentication();
app.UseAuthorization();
app.MapHealth();
app.MapRegistry();
app.MapWebApp();
app.Run();
