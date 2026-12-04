using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DentalLab.Api.Identity;

/// <summary>Issues the antiforgery request token for the SPA (ADR 0003 contract).</summary>
[ApiController]
[Route("api/antiforgery")]
public sealed class AntiforgeryController(IAntiforgery antiforgery) : ControllerBase
{
    /// <summary>
    /// Returns <c>{ token }</c> and sets the matching HttpOnly antiforgery cookie. The token is bound
    /// to the current user, so the SPA fetches a new one after login and logout.
    /// </summary>
    [HttpGet("token")]
    [AllowAnonymous]
    public ActionResult<AntiforgeryTokenResponse> Token()
    {
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        return new AntiforgeryTokenResponse(tokens.RequestToken ?? string.Empty);
    }
}

/// <summary>Response of <c>GET /api/antiforgery/token</c>.</summary>
public sealed record AntiforgeryTokenResponse(string Token);
