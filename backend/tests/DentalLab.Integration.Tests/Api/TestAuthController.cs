using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DentalLab.Integration.Tests.Api;

/// <summary>
/// Test-only endpoints for the authentication cookie, 401/403 behavior and antiforgery, without a
/// database. Added only by <see cref="TestApiFactory"/>; the application has no such routes.
/// Login with real users through <c>/api/auth/login</c> is covered by the PostgreSQL tests.
/// </summary>
[ApiController]
[Route("api/test-auth")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "MVC actions must be instance methods.")]
public sealed class TestAuthController : ControllerBase
{
    public const string NeverAllowedPolicy = "TestNeverAllowed";
    public const string UserName = "test-user";

    /// <summary>Signs in a synthetic user with the real application cookie scheme (no database).</summary>
    [HttpPost("sign-in")]
    [AllowAnonymous]
    [IgnoreAntiforgeryToken] // Test-only shortcut for the sign-in itself; the real login is antiforgery-protected.
    public async Task<IActionResult> SignIn()
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Name, UserName)],
            IdentityConstants.ApplicationScheme);
        await HttpContext.SignInAsync(IdentityConstants.ApplicationScheme, new ClaimsPrincipal(identity));
        return NoContent();
    }

    [HttpGet("protected")]
    [Authorize]
    public ActionResult<string> Protected() => User.Identity?.Name ?? string.Empty;

    [HttpGet("forbidden")]
    [Authorize(Policy = NeverAllowedPolicy)]
    public IActionResult Forbidden() => NoContent();

    /// <summary>A state-changing endpoint for signed-in users: antiforgery is validated.</summary>
    [AcceptVerbs("POST", "PUT", "PATCH", "DELETE", Route = "mutation")]
    [Authorize]
    public IActionResult Mutation() => NoContent();

    /// <summary>A state-changing endpoint open to anonymous callers: antiforgery is still validated.</summary>
    [HttpPost("anonymous-mutation")]
    [AllowAnonymous]
    public IActionResult AnonymousMutation() => NoContent();
}

/// <summary>
/// Test-only: an action that declares no authorization at all. Deny by default (T07) must make it
/// unreachable (401 anonymous, 403 signed in).
/// </summary>
[ApiController]
[Route("api/test-undeclared")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "MVC actions must be instance methods.")]
public sealed class TestUndeclaredController : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => NoContent();
}
