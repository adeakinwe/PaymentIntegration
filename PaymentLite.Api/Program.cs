using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using PaymentLite.Api;
using PaymentLite.Api.Data;
using PaymentLite.Api.Exceptions;
using PaymentLite.Api.Interface;
using PaymentLite.Api.RateLimiting;
using PaymentLite.Api.Repository;
using PaymentLite.Api.Services;
using PaymentLite.Api.Services.RateLimiting;
using PaymentLite.Api.Utils;
using Polly;
using Serilog;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .CreateLogger();

builder.Host.UseSerilog();

//Add Controller
builder.Services.AddControllers();

//Global Exception Handling
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

//Add Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "Enter JWT token like: {your token}",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });

    // Only apply auth to [Authorize] endpoints
    options.OperationFilter<AuthorizeCheckOperationFilter>();
});

// DB configuration
var mysqlPassword = builder.Configuration["MYSQL_ROOT_PASSWORD"];

if (string.IsNullOrWhiteSpace(mysqlPassword))
{
    throw new InvalidOperationException("MYSQL_ROOT_PASSWORD is not configured.");
}

var connectionString = builder.Configuration.GetConnectionString("Conn");

if (string.IsNullOrWhiteSpace(connectionString) || !connectionString.Contains("__DB_PASSWORD__"))
{
    throw new InvalidOperationException("MySQL connection string is missing or invalid.");
}

connectionString = connectionString.Replace("__DB_PASSWORD__", mysqlPassword);

builder.Services.AddDbContext<PaymentLiteDbContext>(options =>
    options.UseMySql(
        connectionString,
        ServerVersion.AutoDetect(connectionString)));

// Health Check
builder.Services.AddHealthChecks()
    .AddDbContextCheck<PaymentLiteDbContext>(
        name: "mysql",
        tags: new[] { "ready" })
    .AddCheck<RabbitMqHealthCheck>(
        name: "rabbitmq",
        tags: new[] { "ready" })
    .AddCheck<RedisHealthCheck>(
        "redis",
        tags: new[] { "ready" });

// HTTP Client
var gatewaySecret = builder.Configuration["Gateway:SecretKey"];

if (string.IsNullOrWhiteSpace(gatewaySecret))
{
    throw new InvalidOperationException("Gateway:SecretKey is not configured.");
}

builder.Services.AddHttpClient<IPaymentGateway, PaymentGateway>(
    client =>
    {
        client.BaseAddress = new Uri(
            "https://api.paymentgateway.co/");

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(
                "Bearer",
                gatewaySecret);

        // Request timeout control by Polly.
        client.Timeout = Timeout.InfiniteTimeSpan;
    }).AddResilienceHandler(
        "payment-gateway-circuit-breaker",
        static pipeline =>
        {
            //Circuit breaker
            pipeline.AddCircuitBreaker(
                new HttpCircuitBreakerStrategyOptions
                {
                    FailureRatio = 0.5,
                    MinimumThroughput = 2,
                    SamplingDuration = TimeSpan.FromMinutes(1),
                    BreakDuration = TimeSpan.FromSeconds(30)
                });

            // Timeout
            pipeline.AddTimeout(
                TimeSpan.FromSeconds(10));
        });

//Register Repos and Services
builder.Services.AddScoped<IAccountRepository, AccountRepository>();
builder.Services.AddScoped<IPaymentRepository, PaymentRepository>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddScoped<IIdempotencyRepository, IdempotencyRepository>();
builder.Services.AddScoped<IOutboxRepository, OutboxRepository>();
//builder.Services.AddHostedService<OutboxProcessor>();
builder.Services.AddScoped<PaymentMessageHandler>();
builder.Services.AddScoped<ILedgerService, LedgerService>();
builder.Services.AddScoped<IOpeningBalanceService, OpeningBalanceService>();
builder.Services.AddScoped<IUserRepository, UserRepository>();

//Register RabbitMQ Services
builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection("RabbitMQ"));

builder.Services.AddSingleton<RabbitMqConnectionService>();

builder.Services.AddHostedService(provider =>
    provider.GetRequiredService<RabbitMqConnectionService>());

builder.Services.AddSingleton<RabbitMqPublisher>();
builder.Services.AddHostedService<OutboxPublisher>();
builder.Services.AddHostedService<PaymentConsumer>();
builder.Services.AddHostedService<OutboxRecoveryWorker>();
builder.Services.AddHostedService<DeadLetterCleanupConsumer>();

// Redis
builder.Services.AddSingleton<IRedisRateLimiter,RedisRateLimiter>();
builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
{
    var configuration = sp.GetRequiredService<IConfiguration>();

    var connectionString =
        configuration.GetConnectionString("Redis");

    return ConnectionMultiplexer.Connect(connectionString!);
});

// JWT Authentication configuration
var jwtSettings = builder.Configuration.GetSection("Jwt");

var jwtKey = jwtSettings["Key"];
var jwtIssuer = jwtSettings["Issuer"];
var jwtAudience = jwtSettings["Audience"];

if (string.IsNullOrWhiteSpace(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey) < 32)
{
    throw new InvalidOperationException("Jwt:Key must be configured with at least 32 bytes.");
}

if (string.IsNullOrWhiteSpace(jwtIssuer) || string.IsNullOrWhiteSpace(jwtAudience))
{
    throw new InvalidOperationException("JWT issuer and audience must be configured.");
}

var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwtIssuer,
        ValidAudience = jwtAudience,
        IssuerSigningKey = key
    };
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminOnly", policy =>
        policy.RequireRole("Admin"));
});

var app = builder.Build();

// Test Redis connection ==> Redis failure gracefully handled in RedisMiddleware
/* var redis = app.Services.GetRequiredService<IConnectionMultiplexer>();

var database = redis.GetDatabase();

await database.PingAsync(); 

app.Logger.LogInformation("Redis connection successful."); */

// Test Global Exception Handling
app.UseExceptionHandler();

app.MapGet("/test-not-found", () =>
{
    throw new NotFoundException(
        "The requested payment was not found.");
})
.WithName("TestNotFound")
.WithTags("Testing")
.ProducesProblem(StatusCodes.Status404NotFound)
.ProducesProblem(StatusCodes.Status500InternalServerError);

// Liveness: confirms that the API process is running.
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false
});

// Readiness: checks whether required dependencies are available.
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";

        await context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString()
        });
    }
});

// Database Migration
DbUpdate.PopulateDb(app);

var env = app.Environment;

//app.UseHttpsRedirection();

// Configure the HTTP request pipeline.
app.UseSwagger();
app.UseSwaggerUI();

app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<RedisRateLimitingMiddleware>();
app.UseAuthorization();
app.MapControllers();

app.Run();
