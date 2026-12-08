using System.Net;
using System.Text.Json;
using DentalLab.Application.Customers;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Customers;
using DentalLab.Integration.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Customers and dentist contacts (T10, D001) against real PostgreSQL: permissions, validation,
/// search and paging, ownership of dentist contacts, deactivation instead of deleting history,
/// optimistic concurrency, database constraints and audit in the same transaction.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class CustomerTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    // ---- Permissions ----------------------------------------------------------------------------------

    [Fact]
    public async Task CustomerEndpointsRequireTheirPermissions()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var dentistId = await CreateDentistAsync(admin, customerId, "Dr. Arben");
        await CreateUserAsync("none", await CreateRoleAsync("Pa klientë", [.. Permissions.All.Where(permission => !permission.StartsWith("Customers.", StringComparison.Ordinal))]));
        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues", Permissions.CustomersView));
        var none = await SignInAsync("none");
        var viewer = await SignInAsync("viewer");
        var reads = new[] { "/api/customers", $"/api/customers/{customerId}", $"/api/customers/{customerId}/dentists", $"/api/customers/{customerId}/dentists/{dentistId}" };

        using (var anonymous = await GetAsync(NewClient(), "/api/customers"))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        foreach (var path in reads)
        {
            using var forbidden = await GetAsync(none, path);
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
            using var allowed = await GetAsync(viewer, path);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        var writes = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Post, "/api/customers", NewCustomer("X")),
            (HttpMethod.Put, $"/api/customers/{customerId}", UpdateBody("X", version: 0)),
            (HttpMethod.Delete, $"/api/customers/{customerId}", null),
            (HttpMethod.Post, $"/api/customers/{customerId}/dentists", new { fullName = "X" }),
            (HttpMethod.Put, $"/api/customers/{customerId}/dentists/{dentistId}", new { fullName = "X", isActive = true, version = 0 }),
            (HttpMethod.Delete, $"/api/customers/{customerId}/dentists/{dentistId}", null),
        };
        foreach (var client in new[] { none, viewer })
        {
            foreach (var (method, path, body) in writes)
            {
                using var response = await SendAsync(client, method, path, body);
                await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
            }
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM customers.customers"));
        Assert.Equal("Klinika Alfa", await Database.ScalarAsync<string>("SELECT \"Name\" FROM customers.customers"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM customers.dentists"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" IN ('customer', 'dentist')"));
    }

    // ---- Create, read, validation ----------------------------------------------------------------------

    [Fact]
    public async Task ACustomerIsCreatedNormalizedActiveAndAudited()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var response = await SendAsync(admin, HttpMethod.Post, "/api/customers", new
        {
            name = "  Klinika Dentare Alfa ",
            businessIdentifier = " l12345678a ",
            phone = " 069 000 0000 ",
            email = "info@alfa.al",
            address = " ",
            defaultCurrency = "EUR",
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await JsonAsync(response);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal($"/api/customers/{id}", response.Headers.Location?.AbsolutePath);
        var customer = await GetJsonAsync(admin, $"/api/customers/{id}");
        Assert.Equal("Klinika Dentare Alfa", customer.GetProperty("name").GetString());
        Assert.Equal("L12345678A", customer.GetProperty("businessIdentifier").GetString());
        Assert.Equal("069 000 0000", customer.GetProperty("phone").GetString());
        Assert.Equal(JsonValueKind.Null, customer.GetProperty("address").ValueKind);
        Assert.Equal("EUR", customer.GetProperty("defaultCurrency").GetString());
        Assert.True(customer.GetProperty("isActive").GetBoolean());
        Assert.Empty(customer.GetProperty("dentists").EnumerateArray());

        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "ActorUserId" = '{adminId}' AND "EntityId" = '{id}' AND "CorrelationId" IS NOT NULL
               AND "Changes"->>'defaultCurrency' = 'EUR'
               AND "Changes"::text NOT LIKE '%Alfa%' AND "Changes"::text NOT LIKE '%alfa.al%'
            FROM audit.entries WHERE "Action" = 'customer.created'
            """));
    }

    [Fact]
    public async Task InvalidCustomersAreRejectedByFieldAndLeaveNoTrace()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var response = await SendAsync(admin, HttpMethod.Post, "/api/customers", new
        {
            name = " ",
            businessIdentifier = "L-123",
            email = "jo-email",
            defaultCurrency = "USD",
        });

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        var fields = problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "name", "businessIdentifier", "email", "defaultCurrency" }, fields);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM customers.customers"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'customer'"));
    }

    [Theory]
    [InlineData("eur")]
    [InlineData("LEK")]
    [InlineData("")]
    [InlineData(null)]
    public async Task OnlyAllAndEurAreAcceptedAsCurrency(string? currency)
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var response = await SendAsync(admin, HttpMethod.Post, "/api/customers", new { name = "Klinika", defaultCurrency = currency });

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        // A missing value is rejected by model binding (required, non-nullable), any other by the validator.
        Assert.Contains(problem.GetProperty("errors").EnumerateObject(), error => error.Name.EndsWith("defaultCurrency", StringComparison.OrdinalIgnoreCase));
        using var filter = await GetAsync(admin, "/api/customers?currency=USD");
        await ProblemDetailsAssert.IsProblemAsync(filter, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task TheDatabaseRejectsUnsupportedCurrenciesAndBlankNames()
    {
        var currency = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(
            "INSERT INTO customers.customers (\"Id\", \"Name\", \"DefaultCurrency\", \"IsActive\") VALUES (gen_random_uuid(), 'X', 'USD', true)"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, currency.SqlState);

        var name = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(
            "INSERT INTO customers.customers (\"Id\", \"Name\", \"DefaultCurrency\", \"IsActive\") VALUES (gen_random_uuid(), '  ', 'ALL', true)"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, name.SqlState);

        var orphan = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(
            "INSERT INTO customers.dentists (\"Id\", \"CustomerId\", \"FullName\", \"IsActive\") VALUES (gen_random_uuid(), gen_random_uuid(), 'Dr. X', true)"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, orphan.SqlState);
    }

    [Fact]
    public async Task ABusinessIdentifierBelongsToOneCustomerOnly()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        await CreateCustomerAsync(admin, "Alfa", businessIdentifier: "K11111111A");
        var betaId = await CreateCustomerAsync(admin, "Beta");
        await CreateCustomerAsync(admin, "Gama");

        using var duplicate = await SendAsync(admin, HttpMethod.Post, "/api/customers", NewCustomer("Delta", businessIdentifier: "k11111111a"));
        await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "customer_business_identifier_taken");

        var beta = await GetJsonAsync(admin, $"/api/customers/{betaId}");
        using var update = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{betaId}", UpdateBody("Beta", businessIdentifier: "K11111111A", version: beta.GetProperty("version").GetUInt32()));
        await ProblemDetailsAssert.IsProblemAsync(update, HttpStatusCode.Conflict, "customer_business_identifier_taken");

        var unique = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(
            "INSERT INTO customers.customers (\"Id\", \"Name\", \"BusinessIdentifier\", \"DefaultCurrency\", \"IsActive\") VALUES (gen_random_uuid(), 'X', 'K11111111A', 'ALL', true)"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, unique.SqlState);
        Assert.Equal(3L, await Database.ScalarAsync<long>("SELECT count(*) FROM customers.customers"));
        Assert.Equal(3L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'customer.created'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'customer.updated'"));
    }

    // ---- List, search, paging ----------------------------------------------------------------------------

    [Fact]
    public async Task TheListIsSearchedFilteredAndPagedOnTheServer()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var gama = await CreateCustomerAsync(admin, "Gama 100%", currency: "EUR");
        var alfa = await CreateCustomerAsync(admin, "Alfa", businessIdentifier: "M98765432B", phone: "042 111 222");
        var beta = await CreateCustomerAsync(admin, "Beta", email: "beta@klinika.al");
        await CreateDentistAsync(admin, beta, "Dr. Elira Hoxha");
        await CreateDentistAsync(admin, beta, "Dr. Ilir Hoxha");
        await SetCustomerActiveAsync(admin, alfa, false);

        var all = await GetJsonAsync(admin, "/api/customers");
        Assert.Equal(["Alfa", "Beta", "Gama 100%"], Names(all));
        Assert.Equal(2, all.GetProperty("items")[1].GetProperty("dentistCount").GetInt32());
        Assert.Equal(3, all.GetProperty("totalCount").GetInt32());

        var page = await GetJsonAsync(admin, "/api/customers?page=2&pageSize=2");
        Assert.Equal(["Gama 100%"], Names(page));
        Assert.Equal(2, page.GetProperty("totalPages").GetInt32());

        Assert.Equal(["Alfa"], Names(await GetJsonAsync(admin, "/api/customers?search=m9876")));
        Assert.Equal(["Alfa"], Names(await GetJsonAsync(admin, "/api/customers?search=111%20222")));
        Assert.Equal(["Beta"], Names(await GetJsonAsync(admin, "/api/customers?search=KLINIKA.AL")));
        Assert.Equal(["Beta"], Names(await GetJsonAsync(admin, "/api/customers?search=hoxha")));
        Assert.Equal(["Gama 100%"], Names(await GetJsonAsync(admin, "/api/customers?search=0%25")));
        Assert.Empty(Names(await GetJsonAsync(admin, "/api/customers?search=_")));
        Assert.Equal(["Beta", "Gama 100%"], Names(await GetJsonAsync(admin, "/api/customers?isActive=true")));
        Assert.Equal(["Alfa"], Names(await GetJsonAsync(admin, "/api/customers?isActive=false")));
        Assert.Equal(["Gama 100%"], Names(await GetJsonAsync(admin, "/api/customers?currency=EUR")));
        Assert.Equal(gama, (await GetJsonAsync(admin, "/api/customers?currency=EUR&isActive=true")).GetProperty("items")[0].GetProperty("id").GetGuid());

        using var tooLarge = await GetAsync(admin, "/api/customers?pageSize=101");
        await ProblemDetailsAssert.IsProblemAsync(tooLarge, HttpStatusCode.BadRequest, "validation_failed");
    }

    // ---- Update, deactivation, concurrency -------------------------------------------------------------------

    [Fact]
    public async Task UpdatesAreSavedAndAuditedWithMinimalValues()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateCustomerAsync(admin, "Alfa", phone: "042 000");
        var version = (await GetJsonAsync(admin, $"/api/customers/{id}")).GetProperty("version").GetUInt32();

        using var response = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{id}", UpdateBody("Alfa Dental", phone: "042 999", currency: "EUR", isActive: false, version: version));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await JsonAsync(response);
        Assert.Equal("Alfa Dental", updated.GetProperty("name").GetString());
        Assert.Equal("EUR", updated.GetProperty("defaultCurrency").GetString());
        Assert.False(updated.GetProperty("isActive").GetBoolean());
        Assert.NotEqual(version, updated.GetProperty("version").GetUInt32());
        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT "Changes"->>'nameChanged' = 'true' AND "Changes"->>'phoneChanged' = 'true'
               AND "Changes"->'defaultCurrency'->>'from' = 'ALL' AND "Changes"->'defaultCurrency'->>'to' = 'EUR'
               AND "Changes"->'isActive'->>'to' = 'false'
               AND NOT ("Changes" ? 'emailChanged')
               AND "Changes"::text NOT LIKE '%Alfa%' AND "Changes"::text NOT LIKE '%042%'
            FROM audit.entries WHERE "Action" = 'customer.updated'
            """));

        // Saving unchanged values is accepted but not audited.
        using var same = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{id}", UpdateBody("Alfa Dental", phone: "042 999", currency: "EUR", isActive: false, version: updated.GetProperty("version").GetUInt32()));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'customer.updated'"));
    }

    [Fact]
    public async Task AStaleVersionIsAConflictAndChangesNothing()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateCustomerAsync(admin, "Alfa");
        var version = (await GetJsonAsync(admin, $"/api/customers/{id}")).GetProperty("version").GetUInt32();
        using (var first = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{id}", UpdateBody("Alfa 1", version: version)))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using var stale = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{id}", UpdateBody("Alfa 2", isActive: false, version: version));

        await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        var customer = await GetJsonAsync(admin, $"/api/customers/{id}");
        Assert.Equal("Alfa 1", customer.GetProperty("name").GetString());
        Assert.True(customer.GetProperty("isActive").GetBoolean());
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'customer.updated'"));
    }

    [Fact]
    public async Task ConcurrentUpdatesWithTheSameVersionLetExactlyOneWin()
    {
        await CreateAdministratorAsync("admin");
        var first = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var id = await CreateCustomerAsync(first, "Alfa");
        var version = (await GetJsonAsync(first, $"/api/customers/{id}")).GetProperty("version").GetUInt32();

        var responses = await Task.WhenAll(
            SendAsync(first, HttpMethod.Put, $"/api/customers/{id}", UpdateBody("Nga i pari", version: version)),
            SendAsync(second, HttpMethod.Put, $"/api/customers/{id}", UpdateBody("Nga i dyti", version: version)));

        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            await ProblemDetailsAssert.IsProblemAsync(Assert.Single(responses, response => response.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, "concurrency_conflict");
            Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'customer.updated'"));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task UnknownCustomersAreNotFound()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var unknown = Guid.NewGuid();

        foreach (var path in new[] { $"/api/customers/{unknown}", $"/api/customers/{unknown}/dentists" })
        {
            using var response = await GetAsync(admin, path);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        }

        using var update = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{unknown}", UpdateBody("X", version: 0));
        await ProblemDetailsAssert.IsProblemAsync(update, HttpStatusCode.NotFound, "not_found");
        using var dentist = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{unknown}/dentists", new { fullName = "Dr. X" });
        await ProblemDetailsAssert.IsProblemAsync(dentist, HttpStatusCode.NotFound, "not_found");
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" IN ('customer', 'dentist')"));
    }

    // ---- Dentist contacts -------------------------------------------------------------------------------

    [Fact]
    public async Task ACustomerHasSeveralDentistContacts()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateCustomerAsync(admin, "Klinika Alfa");

        using var created = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{id}/dentists", new { fullName = " Dr. Teuta ", phone = "068 1", email = "teuta@alfa.al" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var teuta = await JsonAsync(created);
        Assert.Equal($"/api/customers/{id}/dentists/{teuta.GetProperty("id").GetGuid()}", created.Headers.Location?.AbsolutePath);
        Assert.Equal("Dr. Teuta", teuta.GetProperty("fullName").GetString());
        Assert.Equal(id, teuta.GetProperty("customerId").GetGuid());
        var arben = await CreateDentistAsync(admin, id, "Dr. Arben");

        var dentists = await GetJsonAsync(admin, $"/api/customers/{id}/dentists");
        Assert.Equal(["Dr. Arben", "Dr. Teuta"], dentists.EnumerateArray().Select(dentist => dentist.GetProperty("fullName").GetString()!).ToArray());
        var customer = await GetJsonAsync(admin, $"/api/customers/{id}");
        Assert.Equal(["Dr. Arben", "Dr. Teuta"], customer.GetProperty("dentists").EnumerateArray().Select(dentist => dentist.GetProperty("fullName").GetString()!).ToArray());

        var version = (await GetJsonAsync(admin, $"/api/customers/{id}/dentists/{arben}")).GetProperty("version").GetUInt32();
        using var deactivate = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{id}/dentists/{arben}", new { fullName = "Dr. Arben", isActive = false, version });
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        Assert.Equal(["Dr. Teuta"], (await GetJsonAsync(admin, $"/api/customers/{id}/dentists?isActive=true")).EnumerateArray().Select(dentist => dentist.GetProperty("fullName").GetString()!).ToArray());
        Assert.Equal(["Dr. Arben"], (await GetJsonAsync(admin, $"/api/customers/{id}/dentists?isActive=false")).EnumerateArray().Select(dentist => dentist.GetProperty("fullName").GetString()!).ToArray());

        using var stale = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{id}/dentists/{arben}", new { fullName = "Dr. Arben B.", isActive = true, version });
        await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");

        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT count(*) = 1 AND bool_and("Changes"->'isActive'->>'to' = 'false' AND "Changes"->>'customerId' = '{id}' AND "Changes"::text NOT LIKE '%Arben%')
            FROM audit.entries WHERE "Action" = 'dentist.updated'
            """));
        Assert.Equal(2L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'dentist.created' AND \"Changes\"->>'customerId' = '{id}'"));
    }

    [Fact]
    public async Task ADentistCanOnlyBeReachedThroughItsOwnCustomer()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var alfa = await CreateCustomerAsync(admin, "Alfa");
        var beta = await CreateCustomerAsync(admin, "Beta");
        var dentist = await CreateDentistAsync(admin, alfa, "Dr. Arben");
        var version = (await GetJsonAsync(admin, $"/api/customers/{alfa}/dentists/{dentist}")).GetProperty("version").GetUInt32();

        using (var read = await GetAsync(admin, $"/api/customers/{beta}/dentists/{dentist}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(read, HttpStatusCode.NotFound, "not_found");
        }

        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{beta}/dentists/{dentist}", new { fullName = "Dr. Rrëmbyer", isActive = false, version }))
        {
            await ProblemDetailsAssert.IsProblemAsync(update, HttpStatusCode.NotFound, "not_found");
        }

        using (var delete = await SendAsync(admin, HttpMethod.Delete, $"/api/customers/{beta}/dentists/{dentist}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(delete, HttpStatusCode.NotFound, "not_found");
        }

        Assert.Empty((await GetJsonAsync(admin, $"/api/customers/{beta}/dentists")).EnumerateArray());
        var unchanged = await GetJsonAsync(admin, $"/api/customers/{alfa}/dentists/{dentist}");
        Assert.Equal("Dr. Arben", unchanged.GetProperty("fullName").GetString());
        Assert.True(unchanged.GetProperty("isActive").GetBoolean());
        Assert.Equal(alfa, unchanged.GetProperty("customerId").GetGuid());
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" IN ('dentist.updated', 'dentist.deleted')"));
    }

    [Fact]
    public async Task InvalidDentistsAreRejectedByField()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateCustomerAsync(admin, "Alfa");

        using var response = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{id}/dentists", new { fullName = " ", email = "jo" });

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.Superset(new HashSet<string> { "fullName", "email" }, problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToHashSet());
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM customers.dentists"));
    }

    // ---- History and deletion ----------------------------------------------------------------------------

    [Fact]
    public async Task ACustomerWithoutHistoryIsDeletedWithItsContacts()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateCustomerAsync(admin, "Gabim");
        await CreateDentistAsync(admin, id, "Dr. Gabim");

        using var response = await SendAsync(admin, HttpMethod.Delete, $"/api/customers/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM customers.customers"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM customers.dentists"));
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'customer.deleted' AND \"EntityId\" = '{id}' AND \"Changes\"->>'dentistCount' = '1'"));
    }

    [Fact]
    public async Task CustomersAndDentistsWithHistoryAreNeverDeleted()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateCustomerAsync(admin, "Alfa");
        var dentist = await CreateDentistAsync(admin, id, "Dr. Arben");

        // Stands in for the later document tables (orders, invoices), which reference customers and
        // dentists with restricting foreign keys.
        await Database.ExecuteAsync(
            $"""
            CREATE TABLE public.history_stand_in (
                "CustomerId" uuid NOT NULL REFERENCES customers.customers ("Id") ON DELETE RESTRICT,
                "DentistId" uuid REFERENCES customers.dentists ("Id") ON DELETE RESTRICT);
            INSERT INTO public.history_stand_in VALUES ('{id}', '{dentist}');
            """);

        using (var deleteDentist = await SendAsync(admin, HttpMethod.Delete, $"/api/customers/{id}/dentists/{dentist}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(deleteDentist, HttpStatusCode.Conflict, "dentist_has_history");
        }

        using (var deleteCustomer = await SendAsync(admin, HttpMethod.Delete, $"/api/customers/{id}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(deleteCustomer, HttpStatusCode.Conflict, "customer_has_history");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM customers.customers"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM customers.dentists"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" IN ('customer.deleted', 'dentist.deleted')"));

        // Deactivation is the way to retire it; the history stays.
        await SetCustomerActiveAsync(admin, id, false);
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM public.history_stand_in"));
        Assert.False((await GetJsonAsync(admin, $"/api/customers/{id}")).GetProperty("isActive").GetBoolean());
    }

    // ---- Use on new documents -----------------------------------------------------------------------------

    [Fact]
    public async Task InactiveCustomersAndDentistsCantBeUsedOnNewDocuments()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var alfa = await CreateCustomerAsync(admin, "Alfa");
        var beta = await CreateCustomerAsync(admin, "Beta");
        var active = await CreateDentistAsync(admin, alfa, "Dr. Aktiv");
        var inactive = await CreateDentistAsync(admin, alfa, "Dr. Joaktiv");
        var dentistVersion = (await GetJsonAsync(admin, $"/api/customers/{alfa}/dentists/{inactive}")).GetProperty("version").GetUInt32();
        using (var deactivate = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{alfa}/dentists/{inactive}", new { fullName = "Dr. Joaktiv", isActive = false, version = dentistVersion }))
        {
            Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        }

        Assert.True((await CheckAsync(alfa, null)).Succeeded);
        Assert.True((await CheckAsync(alfa, active)).Succeeded);
        AssertError(await CheckAsync(alfa, inactive), AdministrationFailure.Conflict, CustomerErrorCodes.DentistInactive);
        AssertError(await CheckAsync(beta, active), AdministrationFailure.Invalid, "validation_failed", "dentistId");
        AssertError(await CheckAsync(Guid.NewGuid(), null), AdministrationFailure.Invalid, "validation_failed", "customerId");

        await SetCustomerActiveAsync(admin, alfa, false);
        AssertError(await CheckAsync(alfa, null), AdministrationFailure.Conflict, CustomerErrorCodes.CustomerInactive);
        AssertError(await CheckAsync(alfa, active), AdministrationFailure.Conflict, CustomerErrorCodes.CustomerInactive);

        await SetCustomerActiveAsync(admin, alfa, true);
        Assert.True((await CheckAsync(alfa, active)).Succeeded);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------

    private async Task<AdministrationResult<Done>> CheckAsync(Guid customerId, Guid? dentistId)
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CustomerService>().CheckUsableForNewDocumentAsync(customerId, dentistId, CancellationToken.None);
    }

    private static void AssertError(AdministrationResult<Done> result, AdministrationFailure kind, string code, string? field = null)
    {
        Assert.False(result.Succeeded);
        Assert.Equal(kind, result.Error!.Kind);
        Assert.Equal(code, result.Error.Code);
        Assert.Equal(field, result.Error.Field);
    }

    private static object NewCustomer(string name, string? businessIdentifier = null, string? phone = null, string? email = null, string currency = "ALL") =>
        new { name, businessIdentifier, phone, email, address = (string?)null, defaultCurrency = currency };

    private static object UpdateBody(string name, uint version, string? businessIdentifier = null, string? phone = null, string currency = "ALL", bool isActive = true) =>
        new { name, businessIdentifier, phone, email = (string?)null, address = (string?)null, defaultCurrency = currency, isActive, version };

    private static async Task<Guid> CreateCustomerAsync(HttpClient client, string name, string? businessIdentifier = null, string? phone = null, string? email = null, string currency = "ALL")
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/customers", NewCustomer(name, businessIdentifier, phone, email, currency));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateDentistAsync(HttpClient client, Guid customerId, string fullName)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/customers/{customerId}/dentists", new { fullName });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>PUT with the customer's current values and the given active flag.</summary>
    private static async Task SetCustomerActiveAsync(HttpClient client, Guid id, bool isActive)
    {
        var current = await GetJsonAsync(client, $"/api/customers/{id}");
        string? Text(string property) => current.GetProperty(property).ValueKind == JsonValueKind.Null ? null : current.GetProperty(property).GetString();
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/customers/{id}", new
        {
            name = Text("name"),
            businessIdentifier = Text("businessIdentifier"),
            phone = Text("phone"),
            email = Text("email"),
            address = Text("address"),
            defaultCurrency = Text("defaultCurrency"),
            isActive,
            version = current.GetProperty("version").GetUInt32(),
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static string[] Names(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()!)];
}
