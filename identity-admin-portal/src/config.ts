const authority = import.meta.env.VITE_KEYCLOAK_AUTHORITY ?? "http://localhost:8280/realms/cleanarchitecture";
const clientId = import.meta.env.VITE_OIDC_CLIENT_ID ?? "cleanarchitecture-admin-ui";
const apiBaseUrl = import.meta.env.VITE_ADMIN_API_URL ?? "http://localhost:8087";

export function normalizeTrustedUrl(value: string, settingName: string): string {
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    throw new Error(`${settingName} must be an absolute URL.`);
  }

  const loopbackHosts = new Set(["localhost", "127.0.0.1", "[::1]"]);
  const isLoopbackHttp = url.protocol === "http:" && loopbackHosts.has(url.hostname);
  if ((url.protocol !== "https:" && !isLoopbackHttp) || url.username || url.password) {
    throw new Error(`${settingName} must use HTTPS, except for credential-free loopback URLs in local development.`);
  }

  return url.toString().replace(/\/$/, "");
}

export const config = {
  authority: normalizeTrustedUrl(authority, "Identity provider authority"),
  clientId,
  apiBaseUrl: normalizeTrustedUrl(apiBaseUrl, "Identity Admin API URL"),
};