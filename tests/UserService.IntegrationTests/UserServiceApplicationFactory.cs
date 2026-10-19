using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace UserService.IntegrationTests;

public sealed class UserServiceApplicationFactory(string connectionString) : WebApplicationFactory<Program> {
    public const string JwtIssuer = "user-service-integration-tests";
    public const string JwtAudience = "integration-test-client";
    public const string JwtKey = "integration-test-signing-key-only-at-least-32-bytes";

    protected override void ConfigureWebHost(IWebHostBuilder builder) {
        builder.UseEnvironment("Testing");

        builder.UseSetting("ConnectionStrings:UserServiceDbConnection", connectionString);
        builder.UseSetting("Jwt:Issuer", JwtIssuer);
        builder.UseSetting("Jwt:Audience", JwtAudience);
        builder.UseSetting("Jwt:Key", JwtKey);
        builder.UseSetting("Jwt:ExpiryMinutes", "10");
    }
}