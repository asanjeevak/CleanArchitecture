import { describe, expect, it } from "vitest";
import { hasAdminRole } from "./adminRoles";

describe("admin navigation role checks", () => {
  it("recognizes only explicit realm roles", () => {
    expect(hasAdminRole({ realm_access: { roles: ["identity.users.read"] } }, "identity.users.read")).toBe(true);
    expect(hasAdminRole({ realm_access: { roles: ["catalog-editor"] } }, "identity.users.read")).toBe(false);
    expect(hasAdminRole(undefined, "identity.users.read")).toBe(false);
  });
});