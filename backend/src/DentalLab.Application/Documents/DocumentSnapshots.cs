using System.Globalization;
using System.Text.RegularExpressions;
using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;

namespace DentalLab.Application.Documents;

/// <summary>
/// The complete, immutable content of one issued quotation or invoice PDF (D015, ADR 0004). It is
/// captured by the issuing transaction (T20 quotations, T23 invoices) and stored with the document;
/// the PDF is rendered only from it, never from live customer, catalog or settings data. Amounts are
/// the persisted backend values: the renderer shows them and never computes or rounds them.
/// </summary>
/// <param name="DocumentType"><see cref="DocumentTypes.Quotation"/> or <see cref="DocumentTypes.Invoice"/>.</param>
/// <param name="Number">The allocated number (<c>QUO-YYYY-NNNNN</c> / <c>INV-YYYY-NNNNN</c>).</param>
/// <param name="IssueDate">The Europe/Tirane business date of issuance.</param>
/// <param name="Currency"><c>ALL</c> or <c>EUR</c>; every amount of the document is in it.</param>
/// <param name="DentistName">The order's dentist contact, when the document has one.</param>
/// <param name="ValidUntil">Quotations only: informational validity (D011); never on invoices.</param>
/// <param name="PrintPatientReferences">
/// The document-specific D002 setting captured at issuance (quotations and invoices have separate
/// settings). When false, no patient reference is printed, whatever the lines carry.
/// </param>
public sealed record DocumentSnapshot(
    string DocumentType,
    string Number,
    DateOnly IssueDate,
    string Currency,
    LaboratorySnapshot Laboratory,
    CustomerSnapshot Customer,
    string? DentistName,
    DateOnly? ValidUntil,
    bool PrintPatientReferences,
    IReadOnlyList<DocumentLineSnapshot> Lines,
    decimal Total,
    string? Notes);

/// <summary>The laboratory as it was at issuance, with the bank account of the document's currency only.</summary>
public sealed record LaboratorySnapshot(
    string Name,
    string? BusinessIdentifier,
    string? Address,
    string? Phone,
    string? Email,
    string? Website,
    BankAccountSnapshot? BankAccount,
    LogoReference? Logo);

/// <summary>The laboratory's bank account for the document currency (D015).</summary>
public sealed record BankAccountSnapshot(string? BankName, string Iban, string? Swift);

/// <summary>
/// The logo file of the settings store at issuance. Logo files are write-once and never deleted, so
/// the reference keeps pointing at the same bytes; the hash is verified before rendering.
/// </summary>
public sealed record LogoReference(string FileName, string Sha256);

/// <summary>The billing customer as it was at issuance.</summary>
public sealed record CustomerSnapshot(string Name, string? BusinessIdentifier, string? Address, string? Phone, string? Email);

/// <summary>One document line from the document's own price snapshot.</summary>
/// <param name="OrderNumber">The source order, where the line comes from one.</param>
/// <param name="PatientReference">Printed only when <see cref="DocumentSnapshot.PrintPatientReferences"/> is true.</param>
public sealed record DocumentLineSnapshot(
    string? ProductCode,
    string Description,
    string? OrderNumber,
    string? PatientReference,
    int Quantity,
    decimal UnitPrice,
    decimal LineTotal);

/// <summary>The PDF template versions; a document is rendered with the version stored with it.</summary>
public static class PdfTemplates
{
    /// <summary>The version new documents are stored with.</summary>
    public const int Current = 1;

    public static bool IsSupported(int version) => version == Current;
}

/// <summary>
/// Produces a PDF from a snapshot (D020: PDFsharp + MigraDoc behind this port). Pure: no database,
/// file system or network access; the caller supplies the verified logo bytes.
/// </summary>
public interface IPdfRenderer
{
    /// <exception cref="InvalidDocumentSnapshotException">For an inconsistent snapshot or an unsupported template version.</exception>
    byte[] Render(DocumentSnapshot snapshot, int templateVersion, byte[]? logo);
}

/// <summary>
/// A snapshot that can't be rendered. The message holds only a stable reason code, never document
/// content (names, patient references or amounts), so it is safe to log.
/// </summary>
public sealed class InvalidDocumentSnapshotException : Exception
{
    public InvalidDocumentSnapshotException()
    {
    }

    public InvalidDocumentSnapshotException(string reason)
        : base("Invalid document snapshot: " + reason)
    {
        Reason = reason;
    }

    public InvalidDocumentSnapshotException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public string Reason { get; } = "invalid";
}

/// <summary>
/// Consistency rules of a snapshot (D007, D014, D015). They reject inconsistent input; they never
/// change a value. Line totals and the total must equal <see cref="Money"/>'s results for the stored
/// quantities and prices, so the PDF can't show a total the backend didn't compute.
/// </summary>
public static partial class DocumentSnapshotRules
{
    /// <exception cref="InvalidDocumentSnapshotException">With the first violated rule as reason.</exception>
    public static void Validate(DocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Require(snapshot.DocumentType is DocumentTypes.Quotation or DocumentTypes.Invoice, "document_type");
        var number = NumberPattern().Match(snapshot.Number ?? string.Empty);
        Require(number.Success && number.Groups["type"].Value == snapshot.DocumentType, "number");
        Require(Currencies.IsSupported(snapshot.Currency), "currency");
        Require(snapshot.Laboratory is not null && !string.IsNullOrWhiteSpace(snapshot.Laboratory.Name), "laboratory");
        Require(snapshot.Customer is not null && !string.IsNullOrWhiteSpace(snapshot.Customer.Name), "customer");
        Require(snapshot.ValidUntil is null || snapshot.DocumentType == DocumentTypes.Quotation, "valid_until");
        Require(snapshot.Laboratory!.BankAccount is null || !string.IsNullOrWhiteSpace(snapshot.Laboratory.BankAccount.Iban), "bank_account");
        Require(snapshot.Laboratory.Logo is null || Sha256Pattern().IsMatch(snapshot.Laboratory.Logo.Sha256 ?? string.Empty), "logo");
        Require(snapshot.Lines is { Count: > 0 }, "lines");

        foreach (var line in snapshot.Lines!)
        {
            Require(line is not null && !string.IsNullOrWhiteSpace(line.Description), "line_description");
            Require(line!.Quantity > 0, "line_quantity");
            Require(Currencies.IsValidAmount(snapshot.Currency, line.UnitPrice), "line_unit_price");
            Require(Currencies.IsValidAmount(snapshot.Currency, line.LineTotal), "line_total");
            Require(Money.LineTotal(snapshot.Currency, line.Quantity, line.UnitPrice) == line.LineTotal, "line_total");
        }

        Require(Currencies.IsValidAmount(snapshot.Currency, snapshot.Total), "total");
        Require(Money.Total(snapshot.Lines.Select(line => line.LineTotal)) == snapshot.Total, "total");
    }

    /// <summary>
    /// A persisted amount as printed: the currency's scale, "," for decimals, a space between thousands,
    /// and the currency code ("12 500 ALL", "1 234,50 EUR", "0 ALL"), like the UI. Independent of the
    /// server's culture data; the value is only written at its scale, never rounded differently. Plain
    /// spaces let a very large amount wrap inside its column instead of overflowing it.
    /// </summary>
    public static string FormatAmount(decimal amount, string currency)
    {
        var scale = Currencies.Scale(currency);
        var digits = Currencies.AtScale(currency, amount).ToString(scale == 0 ? "#,##0" : "#,##0.00", CultureInfo.InvariantCulture);
        return digits.Replace(",", " ", StringComparison.Ordinal).Replace(".", ",", StringComparison.Ordinal) + " " + currency;
    }

    /// <summary>A business date as printed (<c>dd.MM.yyyy</c>).</summary>
    public static string FormatDate(DateOnly date) => date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private static void Require(bool condition, string reason)
    {
        if (!condition)
        {
            throw new InvalidDocumentSnapshotException(reason);
        }
    }

    [GeneratedRegex("^(?<type>QUO|INV)-[0-9]{4}-[0-9]{5,}$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Pattern();
}
