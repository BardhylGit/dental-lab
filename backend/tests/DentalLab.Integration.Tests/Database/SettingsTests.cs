using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Laboratory settings and logo (T09): restricted to Settings.Manage, validated, persisted in the
/// singleton row with optimistic concurrency, audited, and the logo stored write-once under the
/// configured data root.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class SettingsTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    // A valid 1×1 PNG.
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0xFF, 0xD9];

    [Fact]
    public async Task SettingsRequireSettingsManage()
    {
        await CreateAdministratorAsync("admin");
        var role = await CreateRoleAsync("Pa cilësime", [.. Permissions.All.Where(permission => permission != Permissions.SettingsManage)]);
        await CreateUserAsync("other", role);
        var other = await SignInAsync("other");

        using var anonymous = await GetAsync(NewClient(), "/api/settings");
        await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");

        foreach (var (method, path) in new[] { (HttpMethod.Get, "/api/settings"), (HttpMethod.Put, "/api/settings"), (HttpMethod.Get, "/api/settings/logo"), (HttpMethod.Delete, "/api/settings/logo") })
        {
            using var response = method == HttpMethod.Get ? await GetAsync(other, path) : await SendAsync(other, method, path, ValidBody(0));
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
        }

        using var upload = await UploadAsync(other, Png, "logo.png", "image/png");
        await ProblemDetailsAssert.IsProblemAsync(upload, HttpStatusCode.Forbidden, "forbidden");
        Assert.False(Directory.Exists(Path.Combine(DataRoot, "files", "settings")));
    }

    [Fact]
    public async Task TheInitialSettingsAreEmptyWithPatientReferencePrintingOff()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        var settings = await GetJsonAsync(admin, "/api/settings");

        Assert.Equal(string.Empty, settings.GetProperty("name").GetString());
        Assert.False(settings.GetProperty("printPatientReferenceOnQuotations").GetBoolean());
        Assert.False(settings.GetProperty("printPatientReferenceOnInvoices").GetBoolean());
        Assert.Equal(JsonValueKind.Null, settings.GetProperty("logo").ValueKind);
        Assert.Equal(JsonValueKind.Null, settings.GetProperty("allBankAccount").GetProperty("iban").ValueKind);
    }

    [Fact]
    public async Task SettingsAreSavedNormalizedAndAudited()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var version = (await GetJsonAsync(admin, "/api/settings")).GetProperty("version").GetUInt32();

        using var response = await SendAsync(admin, HttpMethod.Put, "/api/settings", ValidBody(version));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await GetJsonAsync(admin, "/api/settings");
        Assert.Equal("Laboratori Dentar Test", saved.GetProperty("name").GetString());
        Assert.Equal("L12345678A", saved.GetProperty("businessIdentifier").GetString());
        Assert.Equal("AL47212110090000000235698741",saved.GetProperty("allBankAccount").GetProperty("iban").GetString());
        Assert.Equal("DE89370400440532013000", saved.GetProperty("eurBankAccount").GetProperty("iban").GetString());
        Assert.Equal("COBADEFFXXX", saved.GetProperty("eurBankAccount").GetProperty("swift").GetString());
        Assert.True(saved.GetProperty("printPatientReferenceOnQuotations").GetBoolean());
        Assert.False(saved.GetProperty("printPatientReferenceOnInvoices").GetBoolean());
        Assert.NotEqual(version, saved.GetProperty("version").GetUInt32());

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM settings.laboratory_settings WHERE \"Name\" = 'Laboratori Dentar Test'"));
        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "ActorUserId" = '{adminId}'
               AND "Changes"->'name'->>'to' = 'Laboratori Dentar Test'
               AND "Changes"->'printPatientReferenceOnQuotations'->>'to' = 'true'
               AND NOT ("Changes" ? 'printPatientReferenceOnInvoices')
            FROM audit.entries WHERE "Action" = 'settings.updated'
            """));
    }

    [Fact]
    public async Task InvalidSettingsAreRejectedByField()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var response = await SendAsync(admin, HttpMethod.Put, "/api/settings", new
        {
            name = " ",
            email = "jo-email",
            businessIdentifier = "L-123",
            allBankAccount = new { bankName = "Banka", iban = (string?)null, swift = (string?)null },
            eurBankAccount = new { bankName = (string?)null, iban = "DE00370400440532013000", swift = "XX" },
            printPatientReferenceOnQuotations = false,
            printPatientReferenceOnInvoices = false,
            version = 0,
        });

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        var fields = problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "name", "email", "businessIdentifier", "allBankAccount.iban", "eurBankAccount.iban", "eurBankAccount.swift" }, fields);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" LIKE 'settings.%'"));
    }

    [Fact]
    public async Task AStaleVersionIsAConflictAndChangesNothing()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var version = (await GetJsonAsync(admin, "/api/settings")).GetProperty("version").GetUInt32();
        using (var first = await SendAsync(admin, HttpMethod.Put, "/api/settings", ValidBody(version)))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using var stale = await SendAsync(admin, HttpMethod.Put, "/api/settings", ValidBody(version, name: "Tjetër"));

        await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        Assert.Equal("Laboratori Dentar Test", (await GetJsonAsync(admin, "/api/settings")).GetProperty("name").GetString());
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'settings.updated'"));
    }

    [Fact]
    public async Task TheSettingsTableHoldsExactlyOneRow()
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            Database.ExecuteAsync("INSERT INTO settings.laboratory_settings (\"Id\", \"Name\", \"PrintPatientReferenceOnQuotations\", \"PrintPatientReferenceOnInvoices\") VALUES (2, 'x', false, false)"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM settings.laboratory_settings"));
    }

    [Fact]
    public async Task TheLogoIsStoredWriteOnceUnderTheDataRootAndAudited()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var first = await UploadAsync(admin, Png, "logo.png", "image/png");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var logo = (await JsonAsync(first)).GetProperty("logo");
        Assert.Equal("image/png", logo.GetProperty("contentType").GetString());
        Assert.Equal(Png.Length, logo.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Png)), logo.GetProperty("sha256").GetString());

        var firstFile = await Database.ScalarAsync<string>("SELECT \"LogoFileName\" FROM settings.laboratory_settings");
        var folder = Path.Combine(DataRoot, "files", "settings");
        Assert.Equal(Png, await File.ReadAllBytesAsync(Path.Combine(folder, firstFile!)));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));

        using (var download = await GetAsync(admin, "/api/settings/logo"))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal("image/png", download.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Png, await download.Content.ReadAsByteArrayAsync());
        }

        // Replacing writes a new file; the previous one is never overwritten or deleted.
        using var second = await UploadAsync(admin, Jpeg, "logo.png", "image/png");
        Assert.Equal("image/jpeg", (await JsonAsync(second)).GetProperty("logo").GetProperty("contentType").GetString());
        Assert.Equal(2, Directory.GetFiles(folder).Length);
        Assert.Equal(Png, await File.ReadAllBytesAsync(Path.Combine(folder, firstFile!)));

        using var remove = await SendAsync(admin, HttpMethod.Delete, "/api/settings/logo");
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(remove)).GetProperty("logo").ValueKind);
        Assert.Equal(2, Directory.GetFiles(folder).Length);
        using var missing = await GetAsync(admin, "/api/settings/logo");
        await ProblemDetailsAssert.IsProblemAsync(missing, HttpStatusCode.NotFound, "not_found");

        Assert.Equal(
            "settings.logo_changed,settings.logo_changed,settings.logo_removed",
            await Database.ScalarAsync<string>("SELECT string_agg(\"Action\", ',' ORDER BY \"Id\") FROM audit.entries WHERE \"Action\" LIKE 'settings.%'"));
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("text")]
    [InlineData("empty")]
    public async Task UnsupportedLogoFilesAreRejectedWithoutStoringAnything(string kind)
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var content = kind switch
        {
            "svg" => "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray(),
            "text" => "not an image"u8.ToArray(),
            _ => [],
        };

        using var response = await UploadAsync(admin, content, "logo.png", "image/png");

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("file", out _));
        Assert.False(Directory.Exists(Path.Combine(DataRoot, "files", "settings")) && Directory.GetFiles(Path.Combine(DataRoot, "files", "settings")).Length > 0);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" LIKE 'settings.%'"));
    }

    [Fact]
    public async Task ALogoOverTheSizeLimitIsRejected()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var content = new byte[(1024 * 1024) + 1];
        Png.CopyTo(content, 0);

        using var response = await UploadAsync(admin, content, "logo.png", "image/png");

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "payload_too_large");
        Assert.Equal(JsonValueKind.Null, (await GetJsonAsync(admin, "/api/settings")).GetProperty("logo").ValueKind);
    }

    private static object ValidBody(uint version, string name = "Laboratori Dentar Test") => new
    {
        name,
        address = "Rruga e Durrësit 10, Tiranë",
        phone = "+355 4 222 3333",
        email = "info@laboratori.test",
        website = "laboratori.test",
        businessIdentifier = "l12345678a",
        allBankAccount = new { bankName = "Banka Kombëtare", iban = "AL47 2121 1009 0000 0002 3569 8741", swift = (string?)null },
        eurBankAccount = new { bankName = "Banka EUR", iban = "de89 3704 0044 0532 0130 00", swift = "cobadeffxxx" },
        printPatientReferenceOnQuotations = true,
        printPatientReferenceOnInvoices = false,
        version,
    };

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, byte[] content, string fileName, string contentType)
    {
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/settings/logo") { Content = form };
        request.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
        return await client.SendAsync(request);
    }
}
