import { describe, expect, it } from "vitest";
import { normalizeTrustedUrl } from "./config";

describe("admin portal endpoint configuration", () => {
  it("allows local HTTP only for exact loopback hosts", () => {
    expect(normalizeTrustedUrl("http://localhost:8280/realms/cleanarchitecture", "authority"))
      .toBe("http://localhost:8280/realms/cleanarchitecture");
    expect(normalizeTrustedUrl("http://127.0.0.1:8087", "api"))
      .toBe("http://127.0.0.1:8087");
    expect(() => normalizeTrustedUrl("http://localhost.attacker.test", "authority"))
      .toThrow("must use HTTPS");
  });

  it("requires HTTPS for non-loopback hosts and rejects embedded credentials", () => {
    expect(normalizeTrustedUrl("https://identity.example.test/realms/cleanarchitecture", "authority"))
      .toBe("https://identity.example.test/realms/cleanarchitecture");
    expect(() => normalizeTrustedUrl("http://identity.example.test", "authority"))
      .toThrow("must use HTTPS");
    expect(() => normalizeTrustedUrl("https://user:password@identity.example.test", "authority"))
      .toThrow("must use HTTPS");
  });

  it("rejects malformed or non-HTTP endpoint values", () => {
    expect(() => normalizeTrustedUrl("not a url", "authority"))
      .toThrow("must be an absolute URL");
    expect(() => normalizeTrustedUrl("ftp://identity.example.test", "authority"))
      .toThrow("must use HTTPS");
  });
});