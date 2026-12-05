<p align="center">
  <img src="docs/assets/invoiceflow-banner.svg" alt="InvoiceFlow — Accounts Payable &amp; Invoice Workflow" width="100%" />
</p>

**InvoiceFlow** is a self-hosted accounts payable workspace for small finance teams. Review extracted invoice details beside the original, catch duplicate invoices, and route verified bills to a second person for approval and export.

[**Watch the 24-second demo**](docs/invoiceflow-demo.mp4) · [**Run locally**](#quick-start) · [Architecture](#architecture)

## Product tour

<p align="center">
  <img src="docs/assets/invoice-review.png" alt="InvoiceFlow review workspace with the original supplier invoice on the left and extracted and editable fields on the right" width="100%" />
</p>

*Invoice review with a synthetic supplier document.* The narrated demo follows the invoice from upload through approval and CSV/XLSX export. The local demo runs with sample data and requires no AI API key.

## Key capabilities

| Area | What InvoiceFlow delivers |
|---|---|
| **Capture and review** | Upload a PDF, JPEG, or PNG. Compare suggested fields with the original, correct them, or enter the details manually if extraction fails. |
| **Check totals and duplicates** | Reconcile net, tax, and gross amounts, block exact duplicates, and require a written decision on possible matches. |
| **Approve with a second reviewer** | An approver can approve an invoice or send it back with a comment. Approved invoices are read-only. |
| **Export and trace changes** | Export approved invoices to CSV or XLSX and follow edits, approvals, and exports in the audit log. |

## Quick start

### Prerequisites

- Docker Desktop (Linux containers) with Docker Compose

### Launch locally

1. Copy `.env.example` to `.env` and set distinct values for `POSTGRES_PASSWORD` and `DEMO_PASSWORD`. The demo password requires at least 12 characters, including lowercase, uppercase, a digit, and punctuation.

   ```powershell
   Copy-Item .env.example .env
   ```

2. Validate the configuration and start the stack. Compose builds the app and runs the database migrations.

   ```powershell
   docker compose config --quiet
   docker compose up --build -d --wait
   Invoke-RestMethod http://127.0.0.1:8080/health
   ```

3. Open [http://127.0.0.1:8080](http://127.0.0.1:8080) and sign in with `DEMO_PASSWORD` using one of these demo accounts.

| Email | Role | Permissions |
|---|---|---|
| `operator@example.test` | Operator | Suppliers, upload, edit, duplicate resolution, submit, export |
| `approver@example.test` | Approver | Approval queue, approve/return (excluding own uploads), export |
| `admin@example.test` | Administrator | User management, role assignment, deactivation, full audit log |

The Compose setup runs in Development and binds the app and database to localhost. Use `docker compose run --rm migrate` to re-run migrations, or `docker compose down` to stop the stack and keep its data.

### Five-minute walkthrough

1. Sign in as `operator@example.test`, open **Suppliers**, and create `Example Supplies` (`IL`).
2. Open **Invoices → Upload invoice** and upload [samples/invoices/invoice-01.pdf](samples/invoices/invoice-01.pdf).
3. Review the extracted suggestion beside the rendered PDF, click **Apply suggested fields**, select `Example Supplies`, set invoice number to `DEMO-01` (`100.00` net, `18.00` tax, `118.00` gross `ILS`), save, and submit for approval.
4. Sign out, sign in as `approver@example.test`, open `DEMO-01` in **Approvals**, and approve it.
5. In **Invoices**, select `DEMO-01` and export **CSV** or **XLSX**. Sign in as `admin@example.test` to inspect the full trail in **Audit log**.

> [!TIP]
> To simulate extraction edge cases without an API key, upload another synthetic PDF as `fake-partial.pdf` for missing fields or `fake-invalid.pdf` for a schema failure. After a failure, choose **Retry extraction** or **Start manual review**. Uploading the same bytes twice opens a link to the existing invoice. Use a fresh demo database to repeat the full walkthrough.

### Connecting OpenAI extraction

To run extraction against the OpenAI Responses API instead of the default `Fake` provider, set in your environment before starting Compose:

```powershell
$env:INVOICEFLOW_EXTRACTION_PROVIDER = 'OpenAI'
$env:OPENAI_API_KEY = '<your-openai-api-key>'
# Optional model override:
# $env:INVOICEFLOW_OPENAI_MODEL = 'gpt-5.4-mini-2026-03-17'
```

<details>
<summary>Docker subnet troubleshooting (if Docker reports exhausted address pools)</summary>

Save an unused private subnet in `.local/compose-network.yml`:

```yaml
networks:
  default:
    ipam:
      config:
        - subnet: 10.238.254.0/28
```

Then pass `-f docker-compose.yml -f .local/compose-network.yml` to Compose commands.

</details>

## Architecture

[![CI build and test](https://github.com/shibumi2906/InvoiceFlow/actions/workflows/ci.yml/badge.svg)](https://github.com/shibumi2906/InvoiceFlow/actions/workflows/ci.yml)

InvoiceFlow is a modular monolith. ASP.NET Core on .NET 10 serves the React workspace and the API from the same origin. PostgreSQL 17 stores invoice records and extraction jobs, and a protected volume holds the original documents. Docker Compose runs the database, migrations, and application.

```mermaid
flowchart LR
    Browser["React and TypeScript"] --> API["ASP.NET Core 10"]
    API --> App["Application workflows"]
    Worker["Extraction worker"] --> App
    App --> Domain["Domain rules"]
    App --> Ports["Application interfaces"]
    Infrastructure --> Ports
    Infrastructure --> DB[("PostgreSQL 17")]
    Infrastructure --> Files["Original documents"]
    Infrastructure --> Provider["OpenAI Responses API or Fake provider"]
    Migrator["Migration service"] --> DB
```

- The extraction worker claims jobs with `FOR UPDATE SKIP LOCKED`, uses leases and retries, and validates provider output against a JSON Schema.
- C# domain rules reconcile totals with `decimal` arithmetic and `MidpointRounding.AwayFromZero`. PostgreSQL enforces uniqueness for file hashes and supplier/invoice-number pairs at submission and approval.
- ASP.NET Core Identity provides role-based, cookie-authenticated access with antiforgery protection. Exports neutralize spreadsheet formula injection.

[Architecture and data model](docs/architecture.md) · [Architecture decisions](docs/decisions/)

## API and verification

### Contracts &amp; documentation

- Development serves OpenAPI 3.1.1 at `/openapi/v1.json`. [OpenAPI snapshot](docs/openapi.json)
- The HTTP contract covers 25 operations, optimistic concurrency with `version` in JSON bodies, and Problem Details errors. [HTTP contracts](docs/api.md)
- The reproducible extraction evaluation uses 31 synthetic files with labeled field values and duplicate pairs. [Evaluation](docs/evaluation.md) · [Test files](samples/invoices/) · [Ground truth](samples/ground-truth.json)
- [Implementation and verification log](docs/implementation.md) · [AI-assisted development notes](docs/ai-development.md)

### Build &amp; automated tests

Local verification uses .NET SDK `10.0.404`, Node.js `24.18.0`, npm `11.16.0`, and PostgreSQL `17.12` (the integration suite provisions disposable databases via `INVOICEFLOW_TEST_CONNECTION_STRING`):

```powershell
dotnet tool restore
dotnet restore backend/InvoiceFlow.sln --locked-mode
dotnet build backend/InvoiceFlow.sln -c Release --no-restore
$env:INVOICEFLOW_TEST_CONNECTION_STRING = 'Host=127.0.0.1;Port=5432;Database=postgres;Username=invoiceflow;Password=<your-local-postgres-password>'
dotnet test backend/InvoiceFlow.sln -c Release --no-build

npm.cmd --prefix frontend ci
npm.cmd --prefix frontend run build
npm.cmd --prefix frontend run test
```

### Browser acceptance tests

From the project root, create `.env` as described in [Quick start](#quick-start). Use a dedicated Compose project and set `DEMO_PASSWORD` in the same shell, since Playwright reads it from the process environment. Use the same password you set in `.env`.

```powershell
$env:COMPOSE_PROJECT_NAME = 'invoiceflow-e2e'
$env:INVOICEFLOW_HTTP_PORT = '48085'
$env:INVOICEFLOW_DB_PORT = '55432'
$env:INVOICEFLOW_EXTRACTION_PROVIDER = 'Fake'
$env:INVOICEFLOW_E2E_URL = 'http://127.0.0.1:48085'
$env:DEMO_PASSWORD = Read-Host 'DEMO_PASSWORD from .env'
docker compose config --quiet
docker compose up --build -d --wait

npm.cmd --prefix frontend ci
npm.cmd --prefix frontend exec -- playwright install chromium
npm.cmd --prefix frontend run test:e2e
```

To capture product screenshots, run the following against the same disposable stack before tearing it down. The script creates a supplier and approves a synthetic invoice, so use fresh volumes if the sample was already uploaded.

```powershell
node frontend/scripts/capture-screenshots.mjs
```

Find the PNGs in `.local/screenshots/`. Use `npm` in place of `npm.cmd` on Linux and add `--with-deps` when installing Chromium.

When finished, remove the disposable test project's database, files, and session keys with this command.

```powershell
docker compose -p invoiceflow-e2e down --volumes
```

## Scope notes

InvoiceFlow is designed for **single-organization deployments** (`ILS`, `USD`, `EUR`). Multi-tenant SaaS billing, credit notes, automated payments, ERP connectors, and virus scanning are outside the current scope. Live extraction accuracy and token cost benchmarks require configuring an OpenAI API key and running [frontend/scripts/evaluate-samples.mjs](frontend/scripts/evaluate-samples.mjs).
