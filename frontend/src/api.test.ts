import { afterEach, expect, it, vi } from "vitest";
import { parseJson, write } from "./api";

afterEach(() => vi.unstubAllGlobals());

it("preserves extracted decimal source digits without changing counts", () => {
  const result = parseJson<{ netAmount: string; attemptCount: number; lines: Array<{ quantity: string }> }>(
    '{"netAmount":999999999999999999.98,"attemptCount":2,"lines":[{"quantity":1.0001}]}',
  );
  expect(result).toEqual({ netAmount: "999999999999999999.98", attemptCount: 2, lines: [{ quantity: "1.0001" }] });
});

it("lets the browser set the multipart boundary and sends the antiforgery header", async () => {
  const fetch = vi.fn()
    .mockResolvedValueOnce(Response.json({ requestToken: "synthetic-token", headerName: "X-CSRF-TOKEN" }))
    .mockResolvedValueOnce(Response.json({ id: "invoice-id" }, { status: 201 }));
  vi.stubGlobal("fetch", fetch);
  const file = new FormData();
  file.append("file", new Blob(["synthetic"], { type: "application/pdf" }), "invoice.pdf");
  await write("/api/invoices", "POST", file);
  expect(fetch).toHaveBeenNthCalledWith(2, "/api/invoices", {
    method: "POST", headers: { "X-CSRF-TOKEN": "synthetic-token" }, body: file,
  });
});
