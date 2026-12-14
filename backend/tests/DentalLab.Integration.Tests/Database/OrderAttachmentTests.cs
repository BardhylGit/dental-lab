using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DentalLab.Api.Identity;
using DentalLab.Api.Orders;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Order attachments (T18) against real PostgreSQL and an isolated, per-test data root: formats and
/// content checks, limits enforced while streaming, write-once storage with server-generated names,
/// permissions and order scoping, logical removal, the cancelled-order rule under concurrency,
/// database failures after the file was published, and privacy of logs and audit.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class OrderAttachmentTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    private const string PatientMarker = "PACIENTI-ARBEN-77";

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00];
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF\n");
    private static readonly byte[] AsciiStl = Encoding.ASCII.GetBytes("solid k\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nendloop\nendfacet\nendsolid k\n");
    private static readonly byte[] Ply = Encoding.ASCII.GetBytes("ply\nformat ascii 1.0\nelement vertex 1\nproperty float x\nend_header\n0.5\n");
    private static readonly byte[] Obj = Encoding.ASCII.GetBytes("# skanim\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");

    private string AttachmentsFolder => Path.Combine(DataRoot, "files", "attachments");

    [Fact]
    public async Task EveryAllowedFormatIsStoredWriteOnceAndDownloadsAsAnAttachment()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var order = await CreateOrderAsync(admin);
        var files = new (string Name, byte[] Content, string Format, string ContentType)[]
        {
            ("foto.png", Png, "Png", "image/png"),
            ("foto e dhëmbit.JPEG", Jpeg, "Jpeg", "image/jpeg"),
            ("udhëzim.pdf", Pdf, "Pdf", "application/pdf"),
            ("nofulla-binare.stl", BinaryStl(4), "Stl", "application/octet-stream"),
            ("nofulla-tekst.stl", AsciiStl, "Stl", "application/octet-stream"),
            ("skanim.ply", Ply, "Ply", "application/octet-stream"),
            ("model.obj", Obj, "Obj", "application/octet-stream"),
        };

        var ids = new List<Guid>();
        foreach (var file in files)
        {
            using var response = await UploadAsync(admin, order.Id, file.Name, file.Content);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = await JsonAsync(response);
            Assert.Equal(file.Name, created.GetProperty("fileName").GetString());
            Assert.Equal(file.Format, created.GetProperty("format").GetString());
            Assert.Equal(file.ContentType, created.GetProperty("contentType").GetString());
            Assert.Equal(file.Content.Length, created.GetProperty("sizeBytes").GetInt64());
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(file.Content)), created.GetProperty("sha256").GetString());
            Assert.Equal("admin", created.GetProperty("uploadedBy").GetProperty("fullName").GetString());
            AssertNoStorageDetails(created.GetRawText());
            ids.Add(created.GetProperty("id").GetGuid());
        }

        // The files exist under server-generated names with exactly the uploaded bytes; nothing is left over.
        var stored = Directory.GetFiles(AttachmentsFolder).Select(Path.GetFileName).ToHashSet();
        Assert.Equal(files.Length, stored.Count);
        Assert.All(stored, name => Assert.Matches("^[0-9a-f]{32}\\.(png|jpg|pdf|stl|ply|obj)$", name));
        for (var index = 0; index < files.Length; index++)
        {
            var storedName = await Database.ScalarAsync<string>($"SELECT \"StoredName\" FROM orders.order_attachments WHERE \"Id\" = '{ids[index]}'");
            Assert.Equal(files[index].Content, await File.ReadAllBytesAsync(Path.Combine(AttachmentsFolder, storedName!)));
        }

        var list = await GetJsonAsync(admin, $"/api/orders/{order.Id}/attachments");
        Assert.Equal(ids, list.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
        AssertNoStorageDetails(list.GetRawText());

        for (var index = 0; index < files.Length; index++)
        {
            using var download = await GetAsync(admin, $"/api/orders/{order.Id}/attachments/{ids[index]}/download");
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal(files[index].Content, await download.Content.ReadAsByteArrayAsync());
            Assert.Equal(files[index].ContentType, download.Content.Headers.ContentType?.MediaType);
            Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal(files[index].Name, download.Content.Headers.ContentDisposition?.FileNameStar);
            Assert.Equal("nosniff", string.Join(',', download.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal("no-store", download.Headers.CacheControl?.ToString());
        }

        // Audited in the same transaction, without the file name.
        Assert.Equal((long)files.Length, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order_attachment.added'"));
        var changes = await Database.ScalarAsync<string>($"SELECT \"Changes\"::text FROM audit.entries WHERE \"EntityId\" = '{ids[0]}'");
        using var audit = JsonDocument.Parse(changes!);
        Assert.Equal(order.Id, audit.RootElement.GetProperty("orderId").GetGuid());
        Assert.Equal(order.Number, audit.RootElement.GetProperty("number").GetString());
        Assert.Equal("Png", audit.RootElement.GetProperty("format").GetString());
        Assert.DoesNotContain("foto", changes!, StringComparison.Ordinal);

        // Attachments never touch the order or its version.
        Assert.Equal(order.Version, (await GetJsonAsync(admin, $"/api/orders/{order.Id}")).GetProperty("version").GetUInt32());

        // No static route serves the files.
        foreach (var path in new[] { $"/files/attachments/{stored.First()}", $"/attachments/{stored.First()}", $"/api/files/attachments/{stored.First()}" })
        {
            using var direct = await GetAsync(admin, path);
            Assert.Equal(HttpStatusCode.NotFound, direct.StatusCode);
        }
    }

    [Fact]
    public async Task RefusedUploadsLeaveNoRecordNoAuditAndNoFile()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var order = await CreateOrderAsync(admin);
        var path = $"/api/orders/{order.Id}/attachments";

        foreach (var name in new[] { "arkiv.zip", "program.exe", "faqe.html", "vizatim.svg", "skript.js", "dokument.docx", "pa-prapashtese", "foto.png.exe" })
        {
            using var refused = await UploadAsync(admin, order.Id, name, Png);
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.UnsupportedMediaType, "attachment_type_not_allowed");
        }

        var mismatched = new (string Name, byte[] Content)[]
        {
            ("foto.png", Encoding.ASCII.GetBytes("<html><script>alert(1)</script></html>")),
            ("foto.jpg", Png),
            ("vizatim.png", Encoding.ASCII.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")),
            ("udhezim.pdf", [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00]),
            ("nofulla.stl", [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00]),
            ("nofulla.stl", BinaryStl(4)[..^1]),
            ("skanim.ply", Encoding.ASCII.GetBytes("ply\nformat ascii 9.9\nend_header\n")),
            ("model.obj", Encoding.ASCII.GetBytes("v 0 0 0\n<script>x</script>\n")),
            ("bosh.png", []),
        };
        foreach (var (name, content) in mismatched)
        {
            using var refused = await UploadAsync(admin, order.Id, name, content, declaredType: "image/png");
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.BadRequest, "attachment_content_invalid");
        }

        // Not multipart, no file, a non-file field, two files.
        using (var json = await SendAsync(admin, HttpMethod.Post, path, new { file = "x" }))
        {
            await ProblemDetailsAssert.IsProblemAsync(json, HttpStatusCode.UnsupportedMediaType, "unsupported_media_type");
        }

        using (var empty = await PostMultipartAsync(admin, path, new MultipartFormDataContent()))
        {
            await ProblemDetailsAssert.IsProblemAsync(empty, HttpStatusCode.BadRequest, "validation_failed");
        }

        using (var field = await PostMultipartAsync(admin, path, new MultipartFormDataContent { { new StringContent("x"), "file" } }))
        {
            await ProblemDetailsAssert.IsProblemAsync(field, HttpStatusCode.BadRequest, "validation_failed");
        }

        var two = new MultipartFormDataContent { { new ByteArrayContent(Png), "file", "a.png" }, { new ByteArrayContent(Png), "file", "b.png" } };
        using (var twoFiles = await PostMultipartAsync(admin, path, two))
        {
            await ProblemDetailsAssert.IsProblemAsync(twoFiles, HttpStatusCode.BadRequest, "validation_failed");
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.order_attachments"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'order_attachment'"));
        Assert.Empty(Directory.Exists(AttachmentsFolder) ? Directory.GetFiles(AttachmentsFolder) : []);
    }

    [Fact]
    public async Task ClientFileNamesAreOnlyMetadataAndNeverPaths()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var order = await CreateOrderAsync(admin);

        var names = new (string Raw, string Shown)[]
        {
            ("../../evil.png", "evil.png"),
            ("..\\..\\..\\windows\\win.png", "win.png"),
            ("C:\\Users\\teknik\\Desktop\\skanim.png", "skanim.png"),
            ("/etc/passwd.png", "passwd.png"),
            ("evil.png", "evil.png"),
        };
        foreach (var (raw, shown) in names)
        {
            using var response = await UploadAsync(admin, order.Id, raw, Png);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(shown, (await JsonAsync(response)).GetProperty("fileName").GetString());
        }

        // Everything was written inside the attachments folder under unique generated names, and
        // the same name twice never overwrote anything.
        // (The data root also holds the Data Protection keys, outside "files".)
        var written = Directory.GetFiles(Path.Combine(DataRoot, "files"), "*", SearchOption.AllDirectories);
        Assert.All(written, file => Assert.Equal(AttachmentsFolder, Path.GetDirectoryName(file)));
        Assert.Equal(names.Length, written.Length);
        Assert.Equal((long)names.Length, await Database.ScalarAsync<long>("SELECT count(DISTINCT \"StoredName\") FROM orders.order_attachments"));
    }

    [Fact]
    public async Task TheSizeLimitIsEnforcedWhileStreamingWithoutTrustingContentLength()
    {
        await CreateAdministratorAsync("admin");
        var order = await CreateOrderAsync(await SignInAsync("admin"));
        const int Limit = 4096;
        using var limited = new TestApiFactory(Database.ConnectionString, DataRoot, settings: new Dictionary<string, string?>
        {
            [DentalLab.Api.Configuration.CorsConfiguration.AllowedOriginsKey + ":0"] = TestApiFactory.TrustedOrigin,
            [OrderAttachmentsConfiguration.MaxFileSizeKey] = Limit.ToString(CultureInfo.InvariantCulture),
        });
        using var client = limited.CreateHttpsClient();
        using (var login = await IdentityTestData.LoginAsync(client, "admin", Password))
        {
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        }

        // Exactly at the limit is fine.
        using (var atLimit = await UploadAsync(client, order.Id, "kufi.png", Padded(Png, Limit)))
        {
            Assert.Equal(HttpStatusCode.Created, atLimit.StatusCode);
        }

        // One byte more, sent chunked (no Content-Length at all): refused while reading.
        var chunked = new MultipartFormDataContent();
        var stream = new StreamContent(new NonSeekableStream(Padded(Png, Limit + 1)));
        stream.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        chunked.Add(stream, "file", "teper.png");
        using (var tooLarge = await PostMultipartAsync(client, $"/api/orders/{order.Id}/attachments", chunked, chunkedTransfer: true))
        {
            await ProblemDetailsAssert.IsProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, "payload_too_large");
        }

        // A declared Content-Length above the request limit is refused before anything is read.
        using (var declared = await UploadAsync(client, order.Id, "madh.png", Padded(Png, Limit + (2 * 1024 * 1024))))
        {
            await ProblemDetailsAssert.IsProblemAsync(declared, HttpStatusCode.RequestEntityTooLarge, "payload_too_large");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.order_attachments"));
        Assert.Single(Directory.GetFiles(AttachmentsFolder));
        Assert.Empty(Directory.GetFiles(AttachmentsFolder, "*.tmp"));
    }

    [Fact]
    public async Task EachEndpointNeedsOrderAccessAndTheAttachmentPermission()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var order = await CreateOrderAsync(admin);
        var attachment = await UploadAndGetIdAsync(admin, order.Id, "foto.png", Png);

        await CreateUserAsync("ordersOnly", await CreateRoleAsync("Vetëm porosi", Permissions.OrdersView));
        await CreateUserAsync("attachmentsOnly", await CreateRoleAsync("Vetëm skedarë", Permissions.AttachmentsView, Permissions.AttachmentsManage));
        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues", Permissions.OrdersView, Permissions.AttachmentsView));
        await CreateUserAsync("manager", await CreateRoleAsync("Menaxher skedarësh", Permissions.OrdersView, Permissions.AttachmentsManage));
        var list = $"/api/orders/{order.Id}/attachments";
        var download = $"{list}/{attachment}/download";

        foreach (var name in new[] { "ordersOnly", "attachmentsOnly" })
        {
            var client = await SignInAsync(name);
            await AssertForbiddenAsync(await GetAsync(client, list));
            await AssertForbiddenAsync(await GetAsync(client, download));
            await AssertForbiddenAsync(await UploadAsync(client, order.Id, "x.png", Png));
            await AssertForbiddenAsync(await SendAsync(client, HttpMethod.Delete, $"{list}/{attachment}"));
        }

        var viewer = await SignInAsync("viewer");
        Assert.Single((await GetJsonAsync(viewer, list)).EnumerateArray());
        using (var allowed = await GetAsync(viewer, download))
        {
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        await AssertForbiddenAsync(await UploadAsync(viewer, order.Id, "x.png", Png));
        await AssertForbiddenAsync(await SendAsync(viewer, HttpMethod.Delete, $"{list}/{attachment}"));

        var manager = await SignInAsync("manager");
        await AssertForbiddenAsync(await GetAsync(manager, list));
        var added = await UploadAndGetIdAsync(manager, order.Id, "shtese.png", Png);
        using (var removed = await SendAsync(manager, HttpMethod.Delete, $"{list}/{added}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        using (var anonymous = await GetAsync(NewClient(), list))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        // Refused uploads wrote nothing; only the two accepted files exist.
        Assert.Equal(2, Directory.GetFiles(AttachmentsFolder).Length);
    }

    [Fact]
    public async Task AnAttachmentIsOnlyReachableThroughItsOwnOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var first = await CreateOrderAsync(admin);
        var second = await CreateOrderAsync(admin, customerName: "Klinika Tjetër");
        var attachment = await UploadAndGetIdAsync(admin, first.Id, "foto.png", Png);

        using (var other = await GetAsync(admin, $"/api/orders/{second.Id}/attachments/{attachment}/download"))
        {
            await ProblemDetailsAssert.IsProblemAsync(other, HttpStatusCode.NotFound, "not_found");
        }

        using (var removeOther = await SendAsync(admin, HttpMethod.Delete, $"/api/orders/{second.Id}/attachments/{attachment}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(removeOther, HttpStatusCode.NotFound, "not_found");
        }

        Assert.Empty((await GetJsonAsync(admin, $"/api/orders/{second.Id}/attachments")).EnumerateArray());

        var unknown = Guid.NewGuid();
        using (var listUnknown = await GetAsync(admin, $"/api/orders/{unknown}/attachments"))
        {
            await ProblemDetailsAssert.IsProblemAsync(listUnknown, HttpStatusCode.NotFound, "not_found");
        }

        using (var uploadUnknown = await UploadAsync(admin, unknown, "foto.png", Png))
        {
            await ProblemDetailsAssert.IsProblemAsync(uploadUnknown, HttpStatusCode.NotFound, "not_found");
        }

        using (var missing = await GetAsync(admin, $"/api/orders/{first.Id}/attachments/{Guid.NewGuid()}/download"))
        {
            await ProblemDetailsAssert.IsProblemAsync(missing, HttpStatusCode.NotFound, "not_found");
        }

        Assert.Single(Directory.GetFiles(AttachmentsFolder));
    }

    [Fact]
    public async Task RemovalIsLogicalAndKeepsTheFile()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var order = await CreateOrderAsync(admin);
        var kept = await UploadAndGetIdAsync(admin, order.Id, "mbetet.png", Png);
        var removed = await UploadAndGetIdAsync(admin, order.Id, "hiqet.pdf", Pdf);
        var storedName = await Database.ScalarAsync<string>($"SELECT \"StoredName\" FROM orders.order_attachments WHERE \"Id\" = '{removed}'");

        using (var response = await SendAsync(admin, HttpMethod.Delete, $"/api/orders/{order.Id}/attachments/{removed}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        Assert.Equal([kept], (await GetJsonAsync(admin, $"/api/orders/{order.Id}/attachments")).EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
        using (var download = await GetAsync(admin, $"/api/orders/{order.Id}/attachments/{removed}/download"))
        {
            await ProblemDetailsAssert.IsProblemAsync(download, HttpStatusCode.NotFound, "not_found");
        }

        using (var again = await SendAsync(admin, HttpMethod.Delete, $"/api/orders/{order.Id}/attachments/{removed}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(again, HttpStatusCode.NotFound, "not_found");
        }

        // The record and the file are kept; only the deletion metadata is set.
        Assert.Equal(adminId, await Database.ScalarAsync<Guid>($"SELECT \"DeletedByUserId\" FROM orders.order_attachments WHERE \"Id\" = '{removed}' AND \"DeletedAt\" IS NOT NULL"));
        Assert.True(File.Exists(Path.Combine(AttachmentsFolder, storedName!)));
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order_attachment.removed' AND \"EntityId\" = '{removed}'"));
    }

    [Fact]
    public async Task ACancelledOrderKeepsItsAttachmentsReadableButRefusesChanges()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var order = await CreateOrderAsync(admin);
        var attachment = await UploadAndGetIdAsync(admin, order.Id, "foto.png", Png);

        // A delivered order still accepts attachments (they aren't financial data).
        var delivered = await CreateOrderAsync(admin, customerName: "Klinika Dorëzimi");
        var version = delivered.Version;
        foreach (var status in new[] { "InProgress", "Ready", "Delivered" })
        {
            using var step = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{delivered.Id}/status", new { status, version });
            Assert.Equal(HttpStatusCode.OK, step.StatusCode);
            version = (await JsonAsync(step)).GetProperty("version").GetUInt32();
        }

        await UploadAndGetIdAsync(admin, delivered.Id, "dorezuar.png", Png);

        using (var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{order.Id}/cancel", new { reason = "Klienti e tërhoqi", version = order.Version }))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        Assert.Single((await GetJsonAsync(admin, $"/api/orders/{order.Id}/attachments")).EnumerateArray());
        using (var download = await GetAsync(admin, $"/api/orders/{order.Id}/attachments/{attachment}/download"))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        }

        using (var upload = await UploadAsync(admin, order.Id, "vone.png", Png))
        {
            await ProblemDetailsAssert.IsProblemAsync(upload, HttpStatusCode.Conflict, "order_not_editable");
        }

        using (var remove = await SendAsync(admin, HttpMethod.Delete, $"/api/orders/{order.Id}/attachments/{attachment}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(remove, HttpStatusCode.Conflict, "order_not_editable");
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.order_attachments WHERE \"DeletedAt\" IS NULL"));
        Assert.Equal(2, Directory.GetFiles(AttachmentsFolder).Length);
    }

    [Fact]
    public async Task AConcurrentCancellationCanNotSlipBetweenTheCheckAndTheCommit()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var order = await CreateOrderAsync(admin);

        // The cancellation commits while the upload waits on the order row: the upload sees it.
        await using (var connection = new NpgsqlConnection(Database.ConnectionString))
        {
            await connection.OpenAsync();
            Task<HttpResponseMessage> upload;
            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await using (var command = new NpgsqlCommand($"UPDATE orders.orders SET \"Status\" = 'Cancelled' WHERE \"Id\" = '{order.Id}'", connection, transaction))
                {
                    await command.ExecuteNonQueryAsync();
                }

                upload = UploadAsync(admin, order.Id, "gara.png", Png);
                await WaitForLockWaitAsync();
                await transaction.CommitAsync();
            }

            using var refused = await upload;
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.Conflict, "order_not_editable");
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.order_attachments"));
        Assert.Empty(Directory.Exists(AttachmentsFolder) ? Directory.GetFiles(AttachmentsFolder) : []);

        // A lock that ends without a cancellation lets the upload through.
        var other = await CreateOrderAsync(admin, customerName: "Klinika Gara");
        await using (var connection = new NpgsqlConnection(Database.ConnectionString))
        {
            await connection.OpenAsync();
            Task<HttpResponseMessage> upload;
            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await using (var command = new NpgsqlCommand($"SELECT 1 FROM orders.orders WHERE \"Id\" = '{other.Id}' FOR UPDATE", connection, transaction))
                {
                    await command.ExecuteScalarAsync();
                }

                upload = UploadAsync(admin, other.Id, "gara.png", Png);
                await WaitForLockWaitAsync();
                await transaction.RollbackAsync();
            }

            using var accepted = await upload;
            Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        }
    }

    [Fact]
    public async Task ADatabaseFailureAfterPublishingKeepsTheFileAndLeavesNoRecord()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var order = await CreateOrderAsync(admin);
        await Database.ExecuteAsync("""
            CREATE FUNCTION pg_temp_fail_attachment() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'simulated failure'; END $$;
            CREATE TRIGGER fail_attachment BEFORE INSERT ON orders.order_attachments FOR EACH ROW EXECUTE FUNCTION pg_temp_fail_attachment();
            """);

        using (var failed = await UploadAsync(admin, order.Id, PatientMarker + ".png", Png))
        {
            await ProblemDetailsAssert.IsProblemAsync(failed, HttpStatusCode.InternalServerError, "internal_error");
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.order_attachments"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'order_attachment'"));

        // The file was published before the failed commit: it is kept (it might have been referenced)
        // and reported, by its generated name only.
        var orphan = Path.GetFileName(Assert.Single(Directory.GetFiles(AttachmentsFolder)));
        Assert.Empty(Directory.GetFiles(AttachmentsFolder, "*.tmp"));
        Assert.Contains(Factory.Logs.Events, logEvent =>
            logEvent.MessageTemplate.Text.Contains("possible orphan", StringComparison.Ordinal)
            && logEvent.RenderMessage(CultureInfo.InvariantCulture).Contains(orphan, StringComparison.Ordinal));
        AssertNotLogged(PatientMarker);
    }

    [Fact]
    public async Task FileNamesNeverReachLogsOrAudit()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var order = await CreateOrderAsync(admin);
        var id = await UploadAndGetIdAsync(admin, order.Id, PatientMarker + ".stl", BinaryStl(2));
        using (var refused = await UploadAsync(admin, order.Id, PatientMarker + ".exe", Png))
        {
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.UnsupportedMediaType, "attachment_type_not_allowed");
        }

        using (var download = await GetAsync(admin, $"/api/orders/{order.Id}/attachments/{id}/download"))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        }

        using (var removed = await SendAsync(admin, HttpMethod.Delete, $"/api/orders/{order.Id}/attachments/{id}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        AssertNotLogged(PatientMarker);
        AssertNotLogged(DataRoot);
        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Changes\"::text LIKE '%{PatientMarker}%' OR \"Changes\"::text LIKE '%attachments%'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'order_attachment'"));
    }

    // ---- Helpers -----------------------------------------------------------------------------------------

    private sealed record Placed(Guid Id, string Number, uint Version);

    private static async Task<Placed> CreateOrderAsync(HttpClient admin, string customerName = "Klinika Skedar")
    {
        using var customer = await SendAsync(admin, HttpMethod.Post, "/api/customers", new { name = customerName, defaultCurrency = "ALL" });
        Assert.Equal(HttpStatusCode.Created, customer.StatusCode);
        var customerId = (await JsonAsync(customer)).GetProperty("id").GetGuid();
        using var product = await SendAsync(admin, HttpMethod.Post, "/api/products", new { code = "SK-" + Guid.NewGuid().ToString("N")[..6], name = "Kurorë", unit = "copë" });
        Assert.Equal(HttpStatusCode.Created, product.StatusCode);
        var productId = (await JsonAsync(product)).GetProperty("id").GetGuid();
        var productVersion = (await GetJsonAsync(admin, $"/api/products/{productId}")).GetProperty("version").GetUInt32();
        using (var prices = await SendAsync(admin, HttpMethod.Put, $"/api/products/{productId}/prices", new { all = 1000m, eur = (decimal?)null, version = productVersion }))
        {
            Assert.Equal(HttpStatusCode.OK, prices.StatusCode);
        }

        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new { customerId, currency = "ALL", patientReference = PatientMarker, items = new[] { new { productId, quantity = 1 } } }),
        };
        request.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await admin.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await JsonAsync(response);
        return new Placed(order.GetProperty("id").GetGuid(), order.GetProperty("number").GetString()!, order.GetProperty("version").GetUInt32());
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid orderId, string fileName, byte[] content, string declaredType = "application/octet-stream")
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(declaredType);
        return PostMultipartAsync(client, $"/api/orders/{orderId}/attachments", new MultipartFormDataContent { { file, OrderAttachmentsController.FileField, fileName } });
    }

    private static async Task<Guid> UploadAndGetIdAsync(HttpClient client, Guid orderId, string fileName, byte[] content)
    {
        using var response = await UploadAsync(client, orderId, fileName, content);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<HttpResponseMessage> PostMultipartAsync(HttpClient client, string path, MultipartFormDataContent content, bool chunkedTransfer = false)
    {
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
        request.Headers.TransferEncodingChunked = chunkedTransfer ? true : null;
        return await client.SendAsync(request);
    }

    private static async Task AssertForbiddenAsync(HttpResponseMessage response)
    {
        using (response)
        {
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
        }
    }

    private static void AssertNoStorageDetails(string json)
    {
        Assert.DoesNotContain("storedName", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("attachments" + Path.DirectorySeparatorChar, json, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetTempPath().Replace("\\", "\\\\", StringComparison.Ordinal), json, StringComparison.OrdinalIgnoreCase);
    }

    private void AssertNotLogged(string marker)
    {
        foreach (var logEvent in Factory.Logs.Events)
        {
            Assert.DoesNotContain(marker, logEvent.RenderMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.DoesNotContain(marker, string.Join(' ', logEvent.Properties.Values), StringComparison.Ordinal);
            Assert.DoesNotContain(marker, logEvent.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }
    }

    /// <summary>Waits until a session of this database waits for a lock.</summary>
    private async Task WaitForLockWaitAsync()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (await Database.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") >= 1)
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("The upload never waited for the order row.");
    }

    private static byte[] BinaryStl(uint triangles)
    {
        var bytes = new byte[84 + (50 * (int)triangles)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80, 4), triangles);
        return bytes;
    }

    private static byte[] Padded(byte[] start, int length)
    {
        var bytes = new byte[length];
        start.CopyTo(bytes, 0);
        return bytes;
    }

    /// <summary>A stream without a known length, so the client can't send a Content-Length.</summary>
    private sealed class NonSeekableStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
    }
}
