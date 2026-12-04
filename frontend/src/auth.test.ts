import { afterEach, describe, expect, it, vi } from "vitest";
import { getProfile, signIn, signOut } from "./auth";

afterEach(() => vi.unstubAllGlobals());

describe("authentication HTTP client", () => {
  it("represents a missing session as an anonymous user", async () => {
    const fetch = vi.fn().mockResolvedValue(new Response(null, { status: 401 }));
    vi.stubGlobal("fetch", fetch);

    await expect(getProfile()).resolves.toBeNull();
    expect(fetch).toHaveBeenCalledWith("/api/auth/me", { cache: "no-store" });
  });

  it("fetches antiforgery before login and logout", async () => {
    const token = (requestToken: string) => Response.json({ requestToken, headerName: "X-CSRF-TOKEN" });
    const profile = { id: "user", email: "operator@example.test", roles: ["Operator"] };
    const fetch = vi.fn()
      .mockResolvedValueOnce(token("anonymous"))
      .mockResolvedValueOnce(Response.json(profile))
      .mockResolvedValueOnce(token("signed-in"))
      .mockResolvedValueOnce(new Response(null, { status: 204 }));
    vi.stubGlobal("fetch", fetch);

    await expect(signIn(profile.email, "mock-password")).resolves.toEqual(profile);
    await expect(signOut()).resolves.toBeUndefined();

    expect(fetch).toHaveBeenNthCalledWith(1, "/api/auth/csrf", { cache: "no-store" });
    expect(fetch).toHaveBeenNthCalledWith(2, "/api/auth/login", {
      method: "POST",
      headers: { "X-CSRF-TOKEN": "anonymous", "Content-Type": "application/json" },
      body: JSON.stringify({ email: profile.email, password: "mock-password" }),
    });
    expect(fetch).toHaveBeenNthCalledWith(3, "/api/auth/csrf", { cache: "no-store" });
    expect(fetch).toHaveBeenNthCalledWith(4, "/api/auth/logout", {
      method: "POST",
      headers: { "X-CSRF-TOKEN": "signed-in" },
      body: undefined,
    });
  });
});
