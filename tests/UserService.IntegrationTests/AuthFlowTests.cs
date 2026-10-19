using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Testcontainers.PostgreSql;
using UserService.Application.DTOs;
using UserService.Domain.Entities;
using UserService.Infrastructure;

namespace UserService.IntegrationTests;

public class AuthFlowTests {
    [Fact]
    public async Task RegisterThenLogin_WithSameCredentials_PersistsUserAndReturnsValidToken() {
        await using PostgreSqlContainer? postgres = new PostgreSqlBuilder("postgres:17-alpine")
                .WithDatabase("user_service_tests")
                .WithUsername("test_user")
                .WithPassword("test_password")
                .Build();
        await postgres.StartAsync();

        await using UserServiceApplicationFactory application = new(postgres.GetConnectionString());
        using HttpClient client = application.CreateClient(new WebApplicationFactoryClientOptions {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
        });

        await using (AsyncServiceScope scope = application.Services.CreateAsyncScope()) {
            UserServiceDbContext db = scope.ServiceProvider.GetRequiredService<UserServiceDbContext>();
            Assert.Equal(postgres.GetConnectionString(), db.Database.GetConnectionString());
            await db.Database.MigrateAsync();
        }

        RegisterUserRequestDto registration = new() {
                Name = "Integration Test User",
                Email = "test@example.com",
                Password = "Example-password-123!",
                Role = UserRole.User
        };

        using HttpResponseMessage registerResponse = await client.PostAsJsonAsync("/api/users/register", registration);
        Assert.Equal(HttpStatusCode.Created, registerResponse.StatusCode);

        AuthResponseDto? registeredUser = await registerResponse.Content.ReadFromJsonAsync<AuthResponseDto>();
        Assert.NotNull(registeredUser);
        Assert.NotEqual(Guid.Empty, registeredUser.Id);
        Assert.Equal(registration.Name, registeredUser.Name);
        Assert.Equal(registration.Email, registeredUser.Email);
        Assert.Equal(registration.Role, registeredUser.Role);
        Assert.False(string.IsNullOrWhiteSpace(registeredUser.AccessToken));

        await using (AsyncServiceScope scope = application.Services.CreateAsyncScope()) {
            UserServiceDbContext db = scope.ServiceProvider.GetRequiredService<UserServiceDbContext>();
            User savedUser = await db.Users.AsNoTracking().SingleAsync();

            Assert.Equal(registeredUser.Id, savedUser.Id);
            Assert.Equal(registration.Email, savedUser.Email);
            Assert.Equal(registration.Name, savedUser.Name);
            Assert.Equal(registration.Role, savedUser.Role);
            Assert.False(string.IsNullOrWhiteSpace(savedUser.PasswordHash));
            Assert.NotEqual(registration.Password, savedUser.PasswordHash);

            IPasswordHasher<User> hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
            Assert.Equal(PasswordVerificationResult.Success,
                    hasher.VerifyHashedPassword(savedUser, savedUser.PasswordHash, registration.Password));
        }

        using HttpResponseMessage loginResponse = await client.PostAsJsonAsync("/api/users/login",
                new LoginUserRequestDto {
                        Email = registration.Email,
                        Password = registration.Password
                });
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        AuthResponseDto? loggedInUser = await loginResponse.Content.ReadFromJsonAsync<AuthResponseDto>();
        Assert.NotNull(loggedInUser);
        Assert.Equal(registeredUser.Id, loggedInUser.Id);
        Assert.Equal(registration.Name, loggedInUser.Name);
        Assert.Equal(registration.Email, loggedInUser.Email);
        Assert.Equal(registration.Role, loggedInUser.Role);
        Assert.False(string.IsNullOrWhiteSpace(loggedInUser.AccessToken));

        JwtSecurityTokenHandler tokenHandler = new() { MapInboundClaims = false };
        ClaimsPrincipal? principal = tokenHandler.ValidateToken(loggedInUser.AccessToken, new TokenValidationParameters {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey =
                        new SymmetricSecurityKey(Encoding.UTF8.GetBytes(UserServiceApplicationFactory.JwtKey)),
                ValidateIssuer = true,
                ValidIssuer = UserServiceApplicationFactory.JwtIssuer,
                ValidateAudience = true,
                ValidAudience = UserServiceApplicationFactory.JwtAudience,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ClockSkew = TimeSpan.Zero
        }, out _);
        Assert.Equal(registeredUser.Id.ToString(), principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value);
        Assert.Equal(registration.Email, principal.FindFirst(JwtRegisteredClaimNames.Email)?.Value);
    }
}