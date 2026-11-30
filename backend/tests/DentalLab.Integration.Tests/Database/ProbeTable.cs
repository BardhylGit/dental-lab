namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// A test-only table, created in an isolated test database only. It is not
/// part of the application model or of any migration; it exists to exercise constraints,
/// transactions and precision until the first real entities arrive.
/// </summary>
internal static class ProbeTable
{
    public const string CreateSql = """
        CREATE SCHEMA t03_probe;
        CREATE TABLE t03_probe.probe (
            id         integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            code       text           NOT NULL UNIQUE,
            amount     numeric(18, 2) NOT NULL CHECK (amount >= 0),
            created_at timestamptz    NOT NULL
        );
        """;
}
