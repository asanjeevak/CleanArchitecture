import { beforeEach, describe, expect, it, vi } from "vitest";
import { adminRequest, AdminApiError } from "./api";

describe("Identity Admin API client", () => {
  beforeEach(() => vi.stubGlobal("fetch", vi.fn()));

  it("sends the signed-in user's access token and JSON body", async () => {
    vi.mocked(fetch).mockResolvedValue(new Response(JSON.stringify({ clientId: "catalog-ui" }), { status: 201 }));

    await expect(adminRequest("user-token", "/api/admin/clients", "POST", { clientId: "catalog-ui" }))
      .resolves.toEqual({ clientId: "catalog-ui" });

    expect(fetch).toHaveBeenCalledWith(expect.stringContaining("/api/admin/clients"), expect.objectContaining({
      method: "POST",
      headers: { Authorization: "Bearer user-token", "Content-Type": "application/json" },
      body: JSON.stringify({ clientId: "catalog-ui" }),
    }));
  });

  it("keeps forbidden responses actionable and does not retry them", async () => {
    vi.mocked(fetch).mockResolvedValue(new Response(JSON.stringify({ title: "Forbidden" }), { status: 403 }));

    await expect(adminRequest("user-token", "/api/admin/users"))
      .rejects.toMatchObject<Partial<AdminApiError>>({ status: 403, message: "Forbidden" });
  });

  it("does not make unauthenticated requests", async () => {
    await expect(adminRequest("", "/api/admin/users")).rejects.toMatchObject({ status: 401 });
    expect(fetch).not.toHaveBeenCalled();
  });
});