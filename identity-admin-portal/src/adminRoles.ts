export function hasAdminRole(profile: Record<string, unknown> | undefined, role: string): boolean {
  const realmAccess = profile?.realm_access;
  if (!realmAccess || typeof realmAccess !== "object") return false;
  const roles = (realmAccess as { roles?: unknown }).roles;
  return Array.isArray(roles) && roles.includes(role);
}