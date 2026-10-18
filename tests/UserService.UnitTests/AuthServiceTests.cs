using Microsoft.AspNetCore.Identity;
using Moq;
using UserService.Application;
using UserService.Application.Authentication;
using UserService.Application.DTOs;
using UserService.Domain.Entities;

namespace UserService.UnitTests;

public class AuthServiceTests {
    readonly Mock<IUserRepository> _repository = new(MockBehavior.Strict);
    readonly Mock<IPasswordHasher<User>> _passwordHasher = new(MockBehavior.Strict);
    readonly Mock<IJwtTokenService> _tokenService = new(MockBehavior.Strict);

    [Fact]
    public async Task Login_WhenUserDoesNotExist_ReturnsNullAndDoesNotGenerateToken() {
        // the fake repository cannot find this email.
        LoginUserRequestDto request = new() {
                Email = "missing@example.com",
                Password = "example-password"
        };
        _repository
                .Setup(r => r.GetByEmail(request.Email, CancellationToken.None))
                .ReturnsAsync((User?)null);

        AuthService service = CreateService();
        AuthResponseDto? result = await service.Login(request, CancellationToken.None);

        Assert.Null(result);
        _passwordHasher.Verify(h => h.VerifyHashedPassword(
                It.IsAny<User>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _tokenService.Verify(t => t.CreateToken(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task Login_WhenPasswordIsIncorrect_ReturnsNullAndDoesNotGenerateToken() {
        // the user exists, but password verification fails.
        User user = CreateExistingUser();
        LoginUserRequestDto request = new() {
                Email = user.Email,
                Password = "wrong-password"
        };
        _repository
                .Setup(r => r.GetByEmail(user.Email, CancellationToken.None))
                .ReturnsAsync(user);
        _passwordHasher
                .Setup(h => h.VerifyHashedPassword(user, user.PasswordHash, request.Password))
                .Returns(PasswordVerificationResult.Failed);

        AuthService service = CreateService();
        AuthResponseDto? result = await service.Login(request, CancellationToken.None);

        Assert.Null(result);
        _passwordHasher.Verify(h => h.VerifyHashedPassword(user, user.PasswordHash, request.Password), Times.Once);
        _tokenService.Verify(t => t.CreateToken(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task Login_WhenPasswordIsCorrect_ReturnsUserDetailsAndToken() {
        // both the user lookup and password verification succeed.
        User user = CreateExistingUser();
        LoginUserRequestDto request = new() {
                Email = user.Email,
                Password = "correct-password"
        };
        _repository
                .Setup(r => r.GetByEmail(user.Email, CancellationToken.None))
                .ReturnsAsync(user);
        _passwordHasher
                .Setup(h => h.VerifyHashedPassword(user, user.PasswordHash, request.Password))
                .Returns(PasswordVerificationResult.Success);
        _tokenService
                .Setup(t => t.CreateToken(user))
                .Returns("test-access-token");

        AuthService service = CreateService();
        AuthResponseDto? result = await service.Login(request, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(user.Id, result.Id);
        Assert.Equal(user.Name, result.Name);
        Assert.Equal(user.Email, result.Email);
        Assert.Equal(user.Role, result.Role);
        Assert.Equal("test-access-token", result.AccessToken);
        _passwordHasher.Verify(h => h.VerifyHashedPassword(user, user.PasswordHash, request.Password), Times.Once);
        _tokenService.Verify(t => t.CreateToken(user), Times.Once);
    }

    [Fact]
    public async Task Register_WhenEmailAlreadyExists_ReturnsNullAndDoesNotSaveUser() {
        // an account already uses the requested email.
        User user = CreateExistingUser();
        RegisterUserRequestDto request = new() {
                Name = "Another User",
                Email = user.Email,
                Password = "example-password",
                Role = UserRole.User
        };
        _repository
                .Setup(r => r.GetByEmail(user.Email, CancellationToken.None))
                .ReturnsAsync(user);

        AuthService service = CreateService();
        AuthResponseDto? result = await service.Register(request, CancellationToken.None);

        Assert.Null(result);
        _repository.Verify(r => r.Add(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
        _passwordHasher.Verify(h => h.HashPassword(It.IsAny<User>(), It.IsAny<string>()), Times.Never);
        _tokenService.Verify(t => t.CreateToken(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task Register_WhenEmailHasSpacesAndUppercase_LooksUpAndSavesNormalizedEmail() {
        // only the normalized email is configured, so an unnormalized lookup will fail.
        RegisterUserRequestDto request = new() {
                Name = "Test User",
                Email = "  Test@Email.com  ",
                Password = "example-password",
                Role = UserRole.User
        };
        const string normalizedEmail = "test@email.com";
        _repository
                .Setup(r => r.GetByEmail(normalizedEmail, CancellationToken.None))
                .ReturnsAsync((User?)null);
        _passwordHasher
                .Setup(h => h.HashPassword(It.IsAny<User>(), request.Password))
                .Returns("hashed-password");

        User? savedUser = null;
        _repository
                .Setup(r => r.Add(It.IsAny<User>(), CancellationToken.None))
                .Callback<User, CancellationToken>((user, _) => savedUser = user)
                .Returns(Task.CompletedTask);
        _tokenService
                .Setup(t => t.CreateToken(It.IsAny<User>())).Returns("test-access-token");

        AuthService service = CreateService();
        AuthResponseDto? result = await service.Register(request, CancellationToken.None);

        _repository.Verify(r => r.GetByEmail(normalizedEmail, CancellationToken.None), Times.Once);
        _repository.Verify(r => r.Add(It.IsAny<User>(), CancellationToken.None), Times.Once);
        Assert.NotNull(savedUser);
        Assert.Equal(normalizedEmail, savedUser.Email);
        Assert.Equal(request.Name, savedUser.Name);
        Assert.Equal(request.Role, savedUser.Role);
        Assert.Equal("hashed-password", savedUser.PasswordHash);
        Assert.NotEqual(Guid.Empty, savedUser.Id);
        Assert.NotNull(result);
        Assert.Equal(savedUser.Id, result.Id);
        Assert.Equal(normalizedEmail, result.Email);
        Assert.Equal("test-access-token", result.AccessToken);
        _passwordHasher.Verify(h => h.HashPassword(savedUser, request.Password), Times.Once);
        _tokenService.Verify(t => t.CreateToken(savedUser), Times.Once);
    }

    AuthService CreateService() {
        return new AuthService(_repository.Object, _passwordHasher.Object, _tokenService.Object);
    }

    static User CreateExistingUser() {
        return new User {
                Id = Guid.NewGuid(),
                Name = "Test User",
                Email = "test@example.com",
                PasswordHash = "stored-password-hash",
                Role = UserRole.User,
                CreatedAt = DateTime.UtcNow
        };
    }
}