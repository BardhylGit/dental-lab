# Runbook: patient-reference minimization and manual anonymization (D002, T32)

**Audience:** the laboratory's administrator and users with `Orders.Edit`, `Quotations.Manage` or `Invoices.Create`.
**Status:** documented in T32. There is no automated purge in the MVP (D002).

## Rules this procedure follows
- D002 allows only an optional free-text patient reference. There is no patient register. Use initials or a code from the customer, never a full name, birth date or national ID.
- Seeing a reference needs the permission of the order or document that contains it.
- References never appear in logs, error responses or audit values. Audit records only that the reference changed (`patientReferenceChanged: true`), never its value.
- Issued quotations and invoices are immutable financial records and are never deleted (D013, D014, ADR 0004). Their stored PDF snapshot and PDF file are write-once (database trigger, files never overwritten).
- Retention: a reference is kept for as long as its order or document exists. Orders and issued documents are never deleted, so in practice it is kept indefinitely unless it is cleared as described below.

## Where a reference is stored

| Place | Can it be cleared in the application? |
|---|---|
| Order (`orders.orders`) | **Yes**, while the order isn't cancelled: edit the order and empty the field (`Orders.Edit`). Allowed also for delivered and invoiced orders (a non-financial edit) |
| Draft quotation, draft direct invoice | **Yes**: edit the draft and empty the field |
| Issued (or cancelled) quotation, issued (or cancelled) direct invoice | **No**: immutable |
| Cancelled order | **No**: a cancelled order can't be edited |
| Stored PDF snapshot and PDF file of an issued document | **No**: write-once. The reference is in the PDF only if printing was on when the document was issued (Settings → separate options for quotations and invoices) |
| Backups (T34) | Old values stay in older backups until those backups expire under the retention policy |
| Logs, error responses, audit values | Not stored there |

## 1. Minimize up front (daily use)
1. Type only initials or the customer's own case code.
2. In **Settings**, turn printing of patient references off for quotations and/or invoices if customers don't need it. This only affects documents issued afterwards.

## 2. Clear a reference on request (manual anonymization)
1. Find the order: **Porositë** → search (the search also matches the patient reference). Note the order number.
2. If the order isn't cancelled: open it → edit the details → empty **Referenca e pacientit** → save. Audit records `order.updated` with `patientReferenceChanged: true` (no value).
3. Check for draft quotations or draft direct invoices with the same reference and empty the field there too.
4. Check whether the order was quoted or invoiced (order details show the source quotation and the active invoice to users with those permissions). Issued documents keep the reference in their data and PDF. **This procedure doesn't change them.** Report it to whoever handled the request.
5. Record outside the application who asked, when, and which order numbers were cleared. Don't write the patient reference itself in that record.

## 3. What needs a separate decision
Removing a reference from an **issued or cancelled document, its PDF, or a cancelled order** would change an immutable financial record. It would also need database-level changes that bypass the protection triggers. That isn't allowed under the approved rules. If the laboratory's legal obligations require it, raise it as a new decision for approval (together with the accounting and non-fiscal document compliance decision deferred to "before production use"). Don't edit the database or the files by hand.
