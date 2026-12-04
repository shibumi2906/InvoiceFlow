# InvoiceFlow

InvoiceFlow is a portfolio project for processing supplier invoices. The React workspace covers upload, extraction review, approvals, suppliers, user administration, and audit. Approved invoices can be exported as CSV or XLSX. See the [HTTP contracts](docs/api.md) and [SPEC.md](SPEC.md) for the workflow and milestones.

InvoiceFlow brings the original document, proposed fields and approval history into the same workspace. An operator confirms the extracted values, deterministic rules check totals and duplicates, and a second user decides whether to approve the invoice.

- [Short demo video with English narration](docs/invoiceflow-demo.mp4)
- [Architecture and data model](docs/architecture.md)
- [Synthetic evaluation and results](docs/evaluation.md)
- [AI-assisted development notes](docs/ai-development.md)

## Stack and scope

ASP.NET Core on .NET 10 serves the React and TypeScript application. EF Core and PostgreSQL persist invoices, users and leased extraction jobs. ASP.NET Core Identity handles sessions and roles. The application stores original files on a protected volume and can run with either the built-in fake provider or the OpenAI adapter. Docker Compose runs the database, migrations and application. GitHub Actions runs xUnit, Vitest and Playwright.

The demo serves one organization per instance. Its synthetic data, health checks and browser tests cover the workflow. Live extraction accuracy, pilot time savings and operating cost require a separate evaluation. Payments, production onboarding and bookkeeping integrations are outside the MVP.

## Run locally

Use Docker Desktop with the Linux engine running. From the project root, copy `.env.example` to `.env`. Set `POSTGRES_PASSWORD` and `DEMO_PASSWORD` to distinct local values. The demo password must have at least 12 characters, with lowercase, uppercase, a digit and punctuation. Compose binds the app and database to loopback.

```powershell
Copy-Item .env.example .env
# Fill in the two passwords before running the remaining commands.
docker compose config --quiet
docker compose up --build -d --wait
Invoke-RestMethod http://127.0.0.1:8080/health
```

Open http://127.0.0.1:8080 and sign in with the value of `DEMO_PASSWORD` and one of these accounts.

| Email | Role |
|---|---|
| `operator@example.test` | Operator |
| `approver@example.test` | Approver |
| `admin@example.test` | Administrator |

The migration service and demo provisioning can run again via `docker compose run --rm migrate`. Existing demo users keep their passwords and roles. Demo seeding requires the Development environment. Use `docker compose down` to stop the stack and keep its volumes.

## Five-minute demo

1. Sign in as the operator. In **Suppliers**, add `Example Supplies` with country code `IL`.
2. In **Invoices**, choose **Upload invoice** and upload [invoice-01.pdf](samples/invoices/invoice-01.pdf). Wait for **Extracted suggestion** beside the original.
3. Apply the suggestion, select `Example Supplies`, and change the invoice number to `DEMO-01` as printed on the original. The totals should be `100.00` net, `18.00` tax and `118.00` gross in ILS. Save and submit for approval.
4. Sign out and sign in as the approver. Open `DEMO-01` in **Approvals** and approve it.
5. In **Invoices**, select the approved row and download both CSV and XLSX. Sign in as the administrator to inspect the transitions and exports in **Audit log**.

Re-uploading the same PDF opens a link to the existing invoice. To see the recovery path, upload a different synthetic PDF with the name `fake-invalid.pdf` and select **Start manual review** after extraction fails. Use a fresh demo database to repeat the main walkthrough from the beginning.

## Documents and extraction

Originals are kept in the Compose `documents` volume and can be retrieved through the authenticated API. Back up that volume together with PostgreSQL if you want to retain uploaded invoices. When running the API outside Compose, set `Documents__Root` to a writable directory outside the web root. The default is `App_Data/documents` under the API content root.

The Development instance serves the [OpenAPI description](docs/openapi.json) at `/openapi/v1.json`. The [HTTP contracts](docs/api.md) describe request bodies, version handling and business errors.

The default fake provider returns a deterministic synthetic suggestion and requires no API key. Upload a valid synthetic file as `fake-partial.pdf` to simulate missing fields or as `fake-invalid.pdf` to simulate a schema error. Inspect `GET /api/invoices/{id}` for the status and `latestExtraction`. After a failure, the operator can request a fresh extraction or start manual review with the current version. Suggestions remain separate from the fields saved by the operator.

To test live extraction with a synthetic document and an approved budget, set `INVOICEFLOW_EXTRACTION_PROVIDER=OpenAI` and supply `OPENAI_API_KEY` through the local environment before starting Compose. `INVOICEFLOW_OPENAI_MODEL` optionally overrides the pinned model. For a directly hosted API, use `Extraction__Provider=OpenAI` and the same `OPENAI_API_KEY`.

If Docker reports that its predefined address pools are fully subnetted, choose an unused private subnet and save this as `.local/compose-network.yml`. The subnet shown here was available in the local verification environment.

```yaml
networks:
  default:
    ipam:
      config:
        - subnet: 10.238.254.0/28
```

Use `docker compose -f docker-compose.yml -f .local/compose-network.yml up --build -d --wait` for that environment. Pass the same two files to subsequent Compose commands for the project.

## Build and test

Local commands use .NET SDK 10.0.404, Node.js 24.18.0 and npm 11.16.0. Docker can build and run the application with its own SDKs. The Compose database can provide the test connection. Tests create and remove a uniquely named database and need a test-server role with database creation rights.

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

On Linux, use `npm` in place of `npm.cmd`. GitHub Actions runs the same build and test commands with a separate PostgreSQL service. For frontend development on Windows, keep the API at its default port and run `npm.cmd --prefix frontend run dev`. Vite proxies `/api` and `/health` to the API.

### Browser acceptance tests

Run these commands from the project root against a fresh Development Compose project with the fake provider. Playwright uses `DEMO_PASSWORD` from the shell. Set it to the same value Compose uses for the demo accounts. The tests create synthetic suppliers and invoices.

```powershell
$env:COMPOSE_PROJECT_NAME = 'invoiceflow-e2e'
$env:INVOICEFLOW_HTTP_PORT = '48085'
$env:INVOICEFLOW_DB_PORT = '55432'
$env:INVOICEFLOW_EXTRACTION_PROVIDER = 'Fake'
$env:INVOICEFLOW_E2E_URL = 'http://127.0.0.1:48085'
# Set POSTGRES_PASSWORD and DEMO_PASSWORD in your local environment before starting.
docker compose config --quiet
docker compose up --build -d --wait
npm.cmd --prefix frontend ci
npm.cmd --prefix frontend exec -- playwright install chromium
npm.cmd --prefix frontend run test:e2e
docker compose down
```

On Linux, add `--with-deps` to the Playwright install command. After a run, `docker compose down --volumes` also removes the disposable project's database, originals and session keys. Run it only for a project dedicated to tests.

Technical details are in the [implementation plan](docs/implementation.md) and [HTTP contracts](docs/api.md). The default demo uses local data and requires no external AI credentials.
