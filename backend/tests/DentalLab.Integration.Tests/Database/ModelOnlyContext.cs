using DentalLab.Api.Configuration;
using DentalLab.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// A <see cref="DentalLabDbContext"/> built by the design-time factory from an empty configuration:
/// the real model and Npgsql settings, no connection string, and no developer settings files read.
/// For model checks that need no database server.
/// </summary>
internal static class ModelOnlyContext
{
    public static DentalLabDbContext Create() => DentalLabDbContextFactory.Create(new ConfigurationBuilder().Build());
}
