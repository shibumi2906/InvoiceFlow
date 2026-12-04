# InvoiceFlow architecture

InvoiceFlow uses a modular monolith. The API serves the React build from the same origin and runs the background worker. PostgreSQL and the document volume hold durable state. A separate Compose service applies migrations before the API starts.

```mermaid
flowchart LR
    Browser["React workspace"] --> API["ASP.NET Core API"]
    API --> App["Application workflows"]
    Worker["Extraction BackgroundService"] --> App
    App --> Domain["Domain rules"]
    App --> Ports["Application interfaces"]
    Infrastructure --> Ports
    Infrastructure --> DB[("PostgreSQL")]
    Infrastructure --> Files["Protected originals volume"]
    Infrastructure --> Provider["Fake or OpenAI"]
    Migrator["Compose migration service"] --> DB
```

Domain owns invoice states, deterministic financial validation and invariants. Application coordinates use cases through interfaces for persistence, files, extraction and export. Infrastructure implements those interfaces with EF Core, a local file volume, the extraction providers and the export writer. API owns contracts, authorization, antiforgery and dependency registration.

The worker creates a dependency injection scope for database operations and calls the provider outside the transaction. A lease token fences off late attempts. The worker publishes the result and moves the invoice in one transaction. Invoice edits use optimistic versions. Operations affecting duplicate checks take a shared database lock, and a partial unique index reserves the active business key. [Transaction and recovery details](implementation.md#границы-транзакций-и-восстановление).

## Data model

```mermaid
erDiagram
    User ||--o{ Invoice : uploads
    Supplier o|--o{ Invoice : supplies
    DocumentFile ||--|| Invoice : backs
    Invoice ||--o{ ExtractionJob : queues
    ExtractionJob ||--o| ExtractionResult : accepts
    Invoice ||--o{ ApprovalDecision : receives
    User ||--o{ ApprovalDecision : makes
    Invoice ||--o{ ExportBatchInvoice : included_in
    ExportBatch ||--|{ ExportBatchInvoice : includes
    User ||--o{ ExportBatch : requests
```

Invoice lines are an ordered JSONB collection on the invoice. The file row stores its hash and storage metadata. The bytes live in a private volume. Validation issues and duplicate candidates are calculated from current invoice data. Stored duplicate decisions reference both invoice revisions. Audit records capture the actor, action, affected entity and changes. [Schema and migrations](implementation.md#схема-данных-и-миграции).

## Contracts and decisions

- [OpenAPI snapshot](openapi.json) and [HTTP contracts](api.md)
- [Architecture baseline](decisions/0001-mvp-architecture.md)
- [Manual invoice workflow and duplicate checks](decisions/0002-manual-invoice-workflow.md)
- [Extraction queue and lease recovery](decisions/0003-extraction-queue.md)
- [Review, administration and exports](decisions/0004-review-and-exports.md)
