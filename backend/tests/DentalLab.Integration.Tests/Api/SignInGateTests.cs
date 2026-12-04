using DentalLab.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DentalLab.Integration.Tests.Api;

/// <summary>
/// The sign-in gate for inactive and login-disabled employees (D003), checked on the application's
/// real <see cref="SignInManager{TUser}"/>. Identity consults <see cref="IUserConfirmation{TUser}"/>
/// only when <c>SignIn.RequireConfirmedAccount</c> is enabled; without it the gate is registered
/// but never called, and such users could sign in (regression found on Windows, T06).
/// No database is needed: the decision only reads the user's flags.
/// </summary>
public sealed class SignInGateTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public void ConfirmationGateIsEnforcedBySignIn()
    {
        var options = _factory.Services.GetRequiredService<IOptions<IdentityOptions>>().Value;

        Assert.True(options.SignIn.RequireConfirmedAccount);
        Assert.False(options.SignIn.RequireConfirmedEmail);
        Assert.False(options.SignIn.RequireConfirmedPhoneNumber);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    public async Task OnlyActiveUsersWithApplicationAccessCanSignIn(bool isActive, bool canLogin, bool expected)
    {
        using var scope = _factory.Services.CreateScope();
        var signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = "ana", IsActive = isActive, CanLogin = canLogin };

        Assert.Equal(expected, await signInManager.CanSignInAsync(user));
    }
}
