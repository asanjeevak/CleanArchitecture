export interface RuntimeConfig {
  authority: string;
  clientId: string;
  audience: string;
  scopes: string;
  resource?: string;
}

export async function loadRuntimeConfig(): Promise<RuntimeConfig> {
  const response = await fetch("/app-config.json", { cache: "no-store" });
  if (!response.ok) throw new Error("Application configuration is unavailable.");

  const config = (await response.json()) as Partial<RuntimeConfig>;
  if (!config.authority || !config.clientId || !config.audience || !config.scopes) {
    throw new Error("Configure the OIDC authority, client ID, API audience, and scopes before starting the storefront.");
  }

  return config as RuntimeConfig;
}