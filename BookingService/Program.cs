using BookingService.Infrastructure.Diagnostics.HealthChecks;
using Confluent.Kafka;
using System.Text;
using BookingService.Application;
using BookingService.Infrastructure;
using BookingService.Infrastructure.Diagnostics;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using UserService.Application.Authentication;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

const string BOOKING_SERVICE_DB_CONNECTION_STRING = "BookingServiceDbConnection";
const int JWT_CLOCK_SKEW_IN_MINUTES = 1;

const int EXPORT_METRICS_INTERVAL_IN_MS = 1000;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

AddMessaging();
AddAuthentication();
AddHttpClients();
AddPersistence();
AddDependencies();
AddHealthChecks();
AddHostedServices();
AddMetrics();

builder.Services.AddOpenApi();
builder.Services.AddControllers();

WebApplication app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.MapHealthChecks("/health/live", new HealthCheckOptions {
        Predicate = _ => false
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions {
        Predicate = healthCheck => healthCheck.Tags.Contains("ready")
});

if (app.Environment.IsDevelopment()) {
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.Run();
return;

void AddMessaging() {
    builder.Services.AddSingleton<IProducer<string, string>>(sp => {
        IConfiguration configuration = sp.GetRequiredService<IConfiguration>();

        string bootstrapServers = configuration["Kafka:BootstrapServers"]
                                  ?? throw new InvalidOperationException("Kafka bootstrap servers not configured");

        ProducerConfig producerConfig = new() {
                BootstrapServers = bootstrapServers,
                Acks = Acks.All,
                EnableIdempotence = true,
                LingerMs = 5
        };

        return new ProducerBuilder<string, string>(producerConfig).Build();
    });

    builder.Services.AddHostedService<BookingOutboxPublisherService>();
}

void AddAuthentication() {
    builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));

    builder.Services.AddAuthentication(options => {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options => {
                options.MapInboundClaims = false;

                JwtOptions jwtOptions = builder.Configuration.GetSection("Jwt").Get<JwtOptions>()
                                        ?? throw new InvalidOperationException("JWT configuration was not found");

                options.TokenValidationParameters = new TokenValidationParameters {
                        ValidateIssuer = true,
                        ValidateAudience = true,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,
                        ValidIssuer = jwtOptions.Issuer,
                        ValidAudience = jwtOptions.Audience,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key)),
                        ClockSkew = TimeSpan.FromMinutes(JWT_CLOCK_SKEW_IN_MINUTES)
                };
            });

    builder.Services.AddAuthorization();
}

void AddHttpClients() {
    builder.Services.AddHttpClient<IEventApiClient, EventApiClient>(client => {
        client.BaseAddress = new Uri("http://localhost:5076");
    });
}

void AddPersistence() {
    string connectionString = builder.Configuration.GetConnectionString($"{BOOKING_SERVICE_DB_CONNECTION_STRING}")
                              ?? throw new InvalidOperationException(
                                      $"Connection string '{BOOKING_SERVICE_DB_CONNECTION_STRING}' was not found");

    builder.Services.AddDbContext<BookingServiceDbContext>(options => { options.UseNpgsql(connectionString); });
}

void AddDependencies() {
    builder.Services.AddScoped<IBookingService, BookingService.Application.BookingService>();
    builder.Services.AddScoped<IBookingRepository, BookingRepository>();
}

void AddHealthChecks() {
    builder.Services.AddHealthChecks()
            .AddCheck<BookingServiceDatabaseHealthCheck>(
                    "booking-service-db",
                    HealthStatus.Unhealthy,
                    ["ready"])
            .AddCheck<BookingServiceMessagingHealthCheck>(
                    "booking-service-messaging",
                    HealthStatus.Unhealthy,
                    ["ready"]
            )
            .AddCheck<BookingServiceEventApiHealthCheck>(
                    "booking-service-event-api",
                    HealthStatus.Unhealthy,
                    ["ready"]
            );
}

void AddHostedServices() {
    builder.Services.AddHostedService<BookingIntegrationEventConsumerService>();
}

void AddMetrics() {
    builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("BookingService"))
            .WithMetrics(metrics => {
                metrics.AddMeter(BookingServiceMetrics.METER_NAME);
                metrics.AddAspNetCoreInstrumentation();
                metrics.AddOtlpExporter((exporterOptions, metricReaderOptions) => {
                    exporterOptions.Endpoint = new Uri(
                            builder.Configuration["Otlp:MetricsEndpoint"]
                            ?? "http://localhost:9090/api/v1/otlp/v1/metrics");
                    exporterOptions.Protocol = OtlpExportProtocol.HttpProtobuf;
                    metricReaderOptions.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds =
                            EXPORT_METRICS_INTERVAL_IN_MS;
                });
            });
}