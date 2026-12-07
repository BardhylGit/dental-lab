using System.Reflection;
using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DentalLab.Architecture.Tests;

/// <summary>
/// Authorization rules (ADR 0003, T07): every API action declares its authorization explicitly,
/// permissions come only from the catalog, and nothing authorizes by role name.
/// </summary>
public sealed class AuthorizationPolicyTests
{
    private static readonly Assembly Api = typeof(RequirePermissionAttribute).Assembly;

    private static IEnumerable<(Type Controller, MethodInfo Action)> Actions() =>
        Api.GetTypes()
            .Where(type => type is { IsAbstract: false, IsPublic: true } && typeof(ControllerBase).IsAssignableFrom(type))
            .SelectMany(controller => controller
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName && method.GetCustomAttribute<NonActionAttribute>() is null)
                .Select(action => (controller, action)));

    [Fact]
    public void TheApiHasControllerActions() => Assert.NotEmpty(Actions());

    [Fact]
    public void EveryActionDeclaresItsAuthorization()
    {
        var undeclared = Actions()
            .Where(pair => !Declares(pair.Controller) && !Declares(pair.Action))
            .Select(pair => $"{pair.Controller.Name}.{pair.Action.Name}")
            .ToList();

        Assert.True(undeclared.Count == 0, $"Actions without [Authorize], [RequirePermission] or [AllowAnonymous]: {string.Join(", ", undeclared)}.");
    }

    [Fact]
    public void RequiredPermissionsComeFromTheCatalog()
    {
        var attributes = Actions()
            .SelectMany(pair => pair.Controller.GetCustomAttributes<RequirePermissionAttribute>().Concat(pair.Action.GetCustomAttributes<RequirePermissionAttribute>()))
            .ToList();

        Assert.NotEmpty(attributes);
        Assert.All(attributes, attribute =>
        {
            Assert.NotEmpty(attribute.Permissions);
            Assert.All(attribute.Permissions, permission => Assert.True(Permissions.IsDefined(permission), $"'{permission}' is not in the permission catalog."));
        });
    }

    [Fact]
    public void NothingAuthorizesByRoleName()
    {
        var byRole = Actions()
            .SelectMany(pair => pair.Controller.GetCustomAttributes<AuthorizeAttribute>().Concat(pair.Action.GetCustomAttributes<AuthorizeAttribute>()))
            .Where(attribute => !string.IsNullOrEmpty(attribute.Roles))
            .ToList();
        Assert.Empty(byRole);

        var offending = Directory
            .EnumerateFiles(Path.Combine(BackendLayout.SourceRoot, "DentalLab.Api"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(path =>
            {
                var source = File.ReadAllText(path);
                return source.Contains("IsInRole(", StringComparison.Ordinal)
                    || source.Contains("RequireRole(", StringComparison.Ordinal)
                    || source.Contains("Roles =", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(BackendLayout.BackendRoot, path))
            .ToList();
        Assert.True(offending.Count == 0, $"Role-name authorization found in: {string.Join(", ", offending)}.");
    }

    private static bool Declares(MemberInfo member) =>
        member.GetCustomAttributes(inherit: true).Any(attribute => attribute is IAuthorizeData or IAllowAnonymous);
}
