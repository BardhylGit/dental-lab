using DentalLab.Api.Configuration;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DentalLab.Integration.Tests;

/// <summary>Connection string handling (no PostgreSQL server needed).</summary>
public sealed class DatabaseConfigurationTests
{
    [Fact]
    public async Task StartupFailsWithoutConnectionStringAndNamesOnlyTheKey()
    {
        await using var factory = new TestApiFactory(string.Empty);

        var exception = Record.Exception(() => factory.Services);

        Assert.NotNull(exception);
        var message = FullMessage(exception);
        Assert.Contains("ConnectionStrings:" + DatabaseConfiguration.ConnectionStringName, message, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApiRegistersTheSingleDbContextWithTheConfiguredConnectionString()
    {
        await using var factory = new TestApiFactory();

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DentalLabDbContext>();

        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", context.Database.ProviderName);
        Assert.Equal(TestApiFactory.UnusedConnectionString, context.Database.GetConnectionString());
    }

    private static string FullMessage(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
        }

        return string.Join(" | ", messages);
    }
}
