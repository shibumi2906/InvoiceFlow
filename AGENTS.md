# InvoiceFlow engineering instructions

- Read `SPEC.md` and the stage registry before changing the project. Use the criteria of the requested stage and record verification in `docs/implementation.md`.
- Keep Domain independent of EF Core and HTTP. Application depends on Domain. Infrastructure implements integrations. Api owns HTTP contracts and dependency registration.
- Keep C# on .NET 10 and React on the pinned Node/npm toolchain. Update the corresponding lockfile with dependency changes.
- Run the documented build and tests from the project root. Integration tests need a disposable PostgreSQL server and an `INVOICEFLOW_TEST_CONNECTION_STRING` for database creation. Use the Compose migration service for the running app.
- Keep secrets in local environment variables or approved secret storage. Use synthetic documents and Development-only demo accounts. Keep real documents, credentials and local SDKs out of the repository.
- Build each stage in small verifiable changes. Preserve existing behavior outside the stage and document changes to contracts and architectural decisions.
