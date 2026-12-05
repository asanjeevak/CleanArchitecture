import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError, createApiClient } from "./api";

afterEach(() => vi.restoreAllMocks());

describe("createApiClient", () => {
  it("sends the bearer token and JSON body", async () => {
    const fetch = vi.spyOn(globalThis, "fetch").mockResolvedValue({
      ok: true,
      status: 201,
      json: async () => ({ id: "order-1" }),
    } as Response);
    const api = createApiClient("access-token");

    await api.post<{ id: string }>("/api/orders", { customerId: "customer-1" });

    const [, request] = fetch.mock.calls[0];
    const headers = new Headers(request?.headers);
    expect(headers.get("Authorization")).toBe("Bearer access-token");
    expect(headers.get("Content-Type")).toBe("application/json");
    expect(JSON.parse(String(request?.body))).toEqual({ customerId: "customer-1" });
  });

  it("preserves API ProblemDetails for conflict responses", async () => {
    vi.spyOn(globalThis, "fetch").mockResolvedValue({
      ok: false,
      status: 409,
      json: async () => ({ title: "Conflict", detail: "Stock is no longer available." }),
    } as Response);

    await expect(createApiClient("token").post("/api/orders", {})).rejects.toEqual(
      new ApiError(409, "Stock is no longer available."),
    );
  });

  it("handles successful no-content actions", async () => {
    vi.spyOn(globalThis, "fetch").mockResolvedValue({ ok: true, status: 204 } as Response);

    await expect(createApiClient("token").post<void>("/api/orders/id/cancel")).resolves.toBeUndefined();
  });
});