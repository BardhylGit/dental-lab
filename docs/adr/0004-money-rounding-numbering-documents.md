# ADR 0004 — Money, rounding, numbering and financial documents

- **Status:** Accepted (2026-11-29, T01). **Amended 2026-12-14 (T19):** PDF library decided (D020: PDFsharp + MigraDoc, MIT); the PDF state lives in one shared table `documents.document_pdfs` instead of `pdf_*` columns on each document table (see "Implementation (T19)").
- **Decisions:** D006, D007, D009–D016, D020, plus the T01 engineering requirements (financial integrity, idempotency, PDF recovery)

## Context
Quotations, orders, invoices and payments must stay correct when several users work at the same time and requests are retried. Historical prices must never change. Numbers must be unique and never reused. PDFs must be produced offline, and a PDF failure must never corrupt or duplicate a financial document.

## Decision

### Money and rounding
- Currencies are `ALL` and `EUR`, stored as `char(3)` with a check constraint. There is no conversion and never a cross-currency total.
- Amounts are stored as `numeric(18,2)` and calculated with .NET `decimal`. `float` and `double` are never used for money.
- **Scale per currency:** ALL = 0 decimals, EUR = 2 decimals, for entry, validation, rounding and display.
- `LineTotal = Round(Quantity × UnitPrice, scale, MidpointRounding.AwayFromZero)`. `DocumentTotal = Σ LineTotal`.
- Product quantities are positive integers. Material quantities are `numeric(18,3)`.
- The backend computes every total. The UI and PDF show backend values only. Database checks enforce non-negative amounts and positive quantities.
- One shared rounding function exists in Domain and is covered by unit tests (including midpoints such as 0.5 ALL and 0.005 EUR).

### Price snapshots
- Every order, quotation and invoice line stores `StandardPrice`, `SuggestedPrice`, `FinalUnitPrice`, `PriceSource` (`Standard | Customer | Manual`), the currency and the product code and name.
- **Resolution order:** an authorized manual price (`Prices.Override`), otherwise the customer price, otherwise the standard price. A missing price is an error, never zero.
- Catalog changes never touch existing snapshots.
- Lines derived from an order are copied from the order's snapshots and can't be edited. Direct invoice lines may be overridden by an authorized user (D010).

### Document numbering
```mermaid
sequenceDiagram
    participant S as Service (in transaction)
    participant DB as PostgreSQL
    S->>DB: BEGIN
    S->>DB: SELECT ... FROM document_sequence WHERE type=@t AND year=@y FOR UPDATE
    S->>DB: UPDATE document_sequence SET last_value = last_value + 1
    S->>DB: INSERT/UPDATE document SET number = 'INV-2026-00042'
    S->>DB: COMMIT (rollback releases the increment, no gap)
```
- Formats: `ORD-YYYY-NNNNN`, `QUO-YYYY-NNNNN`, `INV-YYYY-NNNNN`. One sequence row per type and Europe/Tirane business year, created on first use.
- An order is numbered at creation. Quotations and invoices are numbered at issuance, so drafts consume no numbers.
- A unique index covers `(type, number)`, and cancelled numbers are never reused.
- Numbering is independent of PDF generation. The mechanism is implemented in **T15** and reused in T19, T20 and T23.

### Documents and lifecycles
- **Quotation:** `Draft → Issued → (Cancelled)`.
  - Created directly, or from an existing order by copying its lines and snapshots.
  - An issued *direct* quotation converts into an order **once**, enforced by a unique link.
  - A quotation created from an order can't be converted.
  - A converted quotation can't be cancelled. `ValidUntil` is informational only.
- **Invoice:** `Draft → Issued → (Cancelled)`.
  - Sources: one order, several orders (same customer and currency), or direct lines.
  - Eligible orders are `Ready` or `Delivered`, must be complete, and must not be on another active issued invoice.
  - Drafts reserve nothing. **At issuance**, the service runs in one transaction:
    1. Locks the selected orders (`FOR UPDATE`).
    2. Re-validates eligibility and the **billing-relevant** data against the draft: customer, currency, products and quantities, snapshots and totals, eligible status, and existing active links. A mismatch returns 409. Non-financial changes, including Ready → Delivered, don't invalidate the draft. No row-version comparison of the whole order is required; the details are finalized in T23.
    3. Inserts the order links. A **partial unique index** on the active order link prevents double invoicing.
    4. Allocates the number.
    5. Stores the full snapshot.
  - The issue date is today's Europe/Tirane date. There are no due dates.
  - While an order is on an active issued invoice, its only permitted status transition is `Ready → Delivered`. Reopening, rework (`Ready → InProgress`), cancellation and financial edits are blocked until the invoice is cancelled (D005).
- **Cancellation** requires the permission and a reason, and is audited. An invoice with active payment allocations can't be cancelled. Cancelling releases the order links in the same transaction. Documents are never deleted. A correction is a new invoice with a new number, and there are no credit notes.
- **Payments:**
  - A payment uses the invoice currency and can be allocated across several invoices of the same customer and currency.
  - Allocations are ≤ the remaining balance. There are no overpayments, prepayments, credit or cross-currency payments.
  - Allocation runs in a transaction that locks the target invoices.
  - Corrections are made by reversal. Status is derived. Methods are `Cash`, `BankTransfer` and `Other`. Backdated payment dates are allowed.

### Targeted idempotency
Order creation, quotation issuance, quotation-to-order conversion, invoice issuance, payment recording and inventory movements accept a client-generated `Idempotency-Key`.
- The key and the resulting resource are stored in the same transaction, behind a unique index.
- A repeat with the same key returns the original result. The same key with a different payload returns 409.
- Ordinary CRUD has no idempotency framework.

### PDF generation and recovery
```mermaid
stateDiagram-v2
    [*] --> Pending : document issued (commit)
    Pending --> Claimed : claim lease (short UPDATE, no lock held after)
    Claimed --> Generated : render to temp + atomic publish + checksum
    Claimed --> Pending : failure or lease expired
    Generated --> [*]
```
- Every issued document stores a complete immutable snapshot (laboratory data including the logo and bank details, customer, lines, totals, patient-reference print flag) and the **template version**.
- A PDF is generated **after** the financial transaction commits. A failure leaves the document `Issued` with `PdfStatus = Pending`, and never alters financial data.
- **Claim:**
  - A short `UPDATE ... SET pdf_claimed_until = now() + lease WHERE id = @id AND pdf_status = 'Pending' AND (pdf_claimed_until IS NULL OR pdf_claimed_until < now())` takes the claim.
  - The background recovery service (at startup and periodically) and on-demand generation (on download) use **the same claim**.
  - No database transaction or row lock is held while rendering. An expired claim, for example after the process was killed or the pool recycled, can be taken again.
- **Publishing:** render to a unique temp file in the target folder, then publish to the final name only if the final file doesn't exist yet. Then mark the document `Generated` with its checksum, provided the claim is still held. Concurrent attempts therefore can't publish conflicting files.
- A successfully generated original PDF is never regenerated or overwritten, including when the logo or template changes later.
- PDFs use embedded local fonts that support ë and ç, plus the mandatory label "Dokument jofiskal". There are no remote assets.
- No Hangfire, RabbitMQ or external job infrastructure. The library (D020: PDFsharp + MigraDoc 6.2.4, MIT, with embedded Noto Sans fonts) sits behind `IPdfRenderer`.

### Implementation (T19)
- One table `documents.document_pdfs` per issued document (unique document type + id, unique number) holds the snapshot (`jsonb`), the template version and the generation state (claim token + `ClaimedUntil`, attempts, retry time, last failure code, then stored name, SHA-256, size, generation time). It is shared by quotations and invoices, so T20/T23 add no PDF columns; the issuing transaction calls `DocumentPdfService.Enqueue` and the row commits with the document. A database trigger keeps the snapshot and identity immutable, the recorded file immutable, and rejects DELETE/TRUNCATE.
- The claim above is implemented as one `UPDATE … RETURNING` with a random claim token (lease 5 min); the result is recorded only by the token holder. Each document has a single deterministic file name, so a file published by an attempt that died before recording it is adopted instead of being rendered again.
- Details, failure codes, retry policy and the deferred T20/T21/T23/T24 integration: decision log, "Document PDF infrastructure (T19)".

### Referential integrity (T20)
- An issued document references its PDF row with a composite foreign key `(PdfId, Id, Number)` → `document_pdfs (Id, DocumentId, DocumentNumber)` (an alternate key on `document_pdfs`), `RESTRICT`, plus a check that the number and every issue field are set together. The document can only point at the PDF row of the same document and number, the row can't be removed, and the number can't change. Quotations use it since T20; invoices (T23) use the same pattern. Details: decision log, "Quotations (T20)".
- One-time quotation conversion (T21) is enforced by the database: `orders.orders.SourceQuotationId` is unique and references `(quotations.Id, Currency)` with `RESTRICT`. Its idempotency reuses the order's own key and fingerprint (no separate table). Details: decision log, "Quotation conversion and PDF download (T21)".

## Alternatives considered
| Alternative | Why rejected |
|---|---|
| PostgreSQL `SEQUENCE` for document numbers | Leaves gaps on rollback; no per-year reset |
| 2 decimals for ALL | Doesn't match lek practice (decided: ALL = 0) |
| Rounding only the document total | Lines and totals could disagree on the PDF |
| Generating the PDF inside the issuing transaction | Long locks; a PDF failure would roll back the financial document |
| Universal idempotency middleware | Unneeded for CRUD; more complexity |
| A job framework (Hangfire) for PDFs | Not justified for one background loop |

## Consequences
- Financial invariants are enforced by both domain code and database constraints, and both are covered by integration tests against real PostgreSQL, including concurrent issuance and allocation.
- PDFs may be briefly `Pending` after issuance. The UI shows a "being generated" state.
- Numbering in T15 has to be generic enough to serve every document type.

## Related tasks
T12, T13 (prices, resolver), T15 (numbering, order snapshots, idempotent creation), T16 (status rules), T19 (PDF infrastructure, storage, recovery), T20–T22 (quotations), T23–T25 (invoices), T26–T27 (payments), T29 (idempotent movements), T31 (per-currency reporting).
