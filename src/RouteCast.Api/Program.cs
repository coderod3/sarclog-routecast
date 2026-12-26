using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.OpenApi;
using RouteCast.Api.Data.Config;
using RouteCast.Api.Hosting;
using RouteCast.Api.Providers;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
if (builder.Environment.IsDevelopment())
    config.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false).AddEnvironmentVariables();
RequiredSettings.Validate(config, builder.Environment);

builder.Services.AddMemoryCache();
builder.Services.AddDatabaseConfiguration(config);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddProviders(config);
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
if (app.Environment.IsDevelopment()) app.UseSwagger().UseSwaggerUI();
else
{
    app.UseForwardedHeaders();
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseCors();
app.MapHealth();
app.MapWebApp();
app.Run();
