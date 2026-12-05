export interface IdentityUser {
  id: string;
  username: string;
  email?: string | null;
  firstName?: string | null;
  lastName?: string | null;
  enabled: boolean;
  passwordSetupRequired?: boolean | null;
  roles?: string[] | null;
}

export interface IdentityRole {
  id: string;
  name: string;
  description?: string | null;
}

export interface IdentityClient {
  clientId: string;
  name?: string | null;
  publicClient: boolean;
  serviceAccountsEnabled: boolean;
}

export interface IdentityClientCreated {
  client: IdentityClient;
  secretReference?: string | null;
}

export interface AuthorizationResource {
  id: string;
  name: string;
  displayName?: string | null;
  type?: string | null;
  uris?: string[] | null;
  scopes?: { id: string; name: string }[] | null;
}

export interface AuthorizationScope {
  id: string;
  name: string;
}

export interface AuthorizationPolicy {
  id: string;
  name: string;
  type: string;
  logic?: string | null;
  decisionStrategy?: string | null;
}

export interface AuthorizationPermission {
  id: string;
  name: string;
  type: string;
  resources?: string[] | null;
  scopes?: string[] | null;
  policies?: string[] | null;
}