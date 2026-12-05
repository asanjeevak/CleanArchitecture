import AddRoundedIcon from "@mui/icons-material/AddRounded";
import AdminPanelSettingsOutlinedIcon from "@mui/icons-material/AdminPanelSettingsOutlined";
import BusinessOutlinedIcon from "@mui/icons-material/BusinessOutlined";
import GroupOutlinedIcon from "@mui/icons-material/GroupOutlined";
import KeyOutlinedIcon from "@mui/icons-material/KeyOutlined";
import LogoutRoundedIcon from "@mui/icons-material/LogoutRounded";
import PolicyOutlinedIcon from "@mui/icons-material/PolicyOutlined";
import ShieldOutlinedIcon from "@mui/icons-material/ShieldOutlined";
import {
  Alert,
  AppBar,
  Avatar,
  Box,
  Button,
  Chip,
  CircularProgress,
  Container,
  Divider,
  IconButton,
  MenuItem,
  Paper,
  Stack,
  Tab,
  Tabs,
  TextField,
  Toolbar,
  Tooltip,
  Typography,
} from "@mui/material";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent, type ReactElement, type ReactNode } from "react";
import { useAuth } from "react-oidc-context";
import { adminRequest, AdminApiError } from "./api";
import { hasAdminRole } from "./adminRoles";
import type {
  AuthorizationPermission,
  AuthorizationPolicy,
  AuthorizationResource,
  AuthorizationScope,
  IdentityClient,
  IdentityClientCreated,
  IdentityRole,
  IdentityUser,
} from "./types";

type Section = "users" | "roles" | "clients" | "authorization";
type Action = { path: string; method?: string; body?: unknown; onResult?: (result: unknown) => void };

const sections: { id: Section; label: string; role: string; icon: ReactElement }[] = [
  { id: "users", label: "People", role: "identity.users.read", icon: <GroupOutlinedIcon /> },
  { id: "roles", label: "Roles", role: "identity.roles.read", icon: <KeyOutlinedIcon /> },
  { id: "clients", label: "Clients", role: "identity.clients.read", icon: <BusinessOutlinedIcon /> },
  { id: "authorization", label: "Authorization", role: "identity.authorization.read", icon: <PolicyOutlinedIcon /> },
];

export function App() {
  const auth = useAuth();
  const [section, setSection] = useState<Section>("users");
  const [notice, setNotice] = useState<{ kind: "success" | "error"; message: string } | null>(null);
  const profile = auth.user?.profile as Record<string, unknown> | undefined;
  const displayName = String(profile?.name ?? profile?.preferred_username ?? profile?.email ?? "Administrator");
  const accessToken = auth.user?.access_token ?? "";
  const queryClient = useQueryClient();
  const change = useMutation({
    mutationFn: ({ path, method = "POST", body }: Action) => adminRequest<unknown>(accessToken, path, method, body),
    onSuccess: async (result, action) => {
      await queryClient.invalidateQueries({ queryKey: ["identity-admin"] });
      action.onResult?.(result);
      setNotice({ kind: "success", message: "Changes saved." });
    },
    onError: (error: Error) => setNotice({ kind: "error", message: error.message }),
  });

  if (auth.isLoading) return <LoadingState />;
  if (auth.error) {
    return <main className="auth-state"><Alert severity="error">Sign-in could not be completed. Retry or contact your identity administrator.</Alert></main>;
  }
  if (!auth.isAuthenticated) {
    return (
      <main className="login-page">
        <Paper className="login-card" elevation={0}>
          <Avatar className="brand-avatar"><ShieldOutlinedIcon /></Avatar>
          <Typography className="eyebrow">NORTHSTAR · SECURITY</Typography>
          <Typography variant="h1">Identity control plane</Typography>
          <Typography color="text.secondary">Manage users, client registrations, roles, and authorization policy in one audited workspace.</Typography>
          <Button fullWidth onClick={() => void auth.signinRedirect()} size="large" variant="contained">Continue with secure sign-in</Button>
          <Typography className="login-footnote" variant="caption">Sign-in uses OpenID Connect authorization code flow with PKCE.</Typography>
        </Paper>
      </main>
    );
  }

  const allowedSections = sections.filter((item) => hasAdminRole(profile, item.role));
  const activeSection = allowedSections.find((item) => item.id === section) ?? allowedSections[0];

  async function signOut() {
    await queryClient.cancelQueries();
    queryClient.clear();
    await auth.signoutRedirect();
  }

  return (
    <Box className="admin-shell">
      <AppBar className="admin-topbar" position="sticky" elevation={0}>
        <Toolbar className="admin-toolbar">
          <Stack alignItems="center" direction="row" spacing={1.5}>
            <Avatar className="brand-avatar brand-avatar-small"><ShieldOutlinedIcon fontSize="small" /></Avatar>
            <Box>
              <Typography className="brand-name">Northstar Identity</Typography>
              <Typography className="brand-caption">ADMINISTRATION</Typography>
            </Box>
          </Stack>
          <Box sx={{ flex: 1 }} />
          <Stack alignItems="center" direction="row" spacing={1.25}>
            <Avatar className="user-avatar">{displayName.slice(0, 1).toUpperCase()}</Avatar>
            <Typography className="user-name" noWrap variant="body2">{displayName}</Typography>
            <Tooltip title="Sign out">
              <IconButton aria-label="Sign out" color="inherit" onClick={() => void signOut()}>
                <LogoutRoundedIcon />
              </IconButton>
            </Tooltip>
          </Stack>
        </Toolbar>
      </AppBar>

      <Container className="page-container" maxWidth="xl">
        <Box className="page-heading">
          <Box>
            <Typography className="eyebrow">IDENTITY OPERATIONS</Typography>
            <Typography component="h1" variant="h1">Administration</Typography>
            <Typography color="text.secondary">A controlled workspace for access lifecycle and policy management.</Typography>
          </Box>
          <Chip icon={<AdminPanelSettingsOutlinedIcon />} label="Protected by API authorization" variant="outlined" />
        </Box>

        {allowedSections.length === 0 ? (
          <Alert severity="warning">Your account can sign in, but it does not have an Identity Admin read role. Ask an administrator to grant the least-privilege role required for your work.</Alert>
        ) : (
          <Paper className="workspace" elevation={0}>
            <Tabs
              aria-label="Identity administration sections"
              className="section-tabs"
              onChange={(_, value: Section) => { setSection(value); setNotice(null); }}
              scrollButtons="auto"
              value={activeSection?.id ?? section}
              variant="scrollable"
            >
              {allowedSections.map((item) => <Tab icon={item.icon} iconPosition="start" key={item.id} label={item.label} value={item.id} />)}
            </Tabs>
            <Divider />
            <Box className="workspace-content">
              {notice && <Alert className="notice" onClose={() => setNotice(null)} severity={notice.kind}>{notice.message}</Alert>}
              {change.isPending && <LinearProgressLabel />}
              {activeSection?.id === "users" && <UsersPanel accessToken={accessToken} onChange={(action) => change.mutate(action)} />}
              {activeSection?.id === "roles" && <RolesPanel accessToken={accessToken} onChange={(action) => change.mutate(action)} />}
              {activeSection?.id === "clients" && <ClientsPanel accessToken={accessToken} onChange={(action) => change.mutate(action)} />}
              {activeSection?.id === "authorization" && <AuthorizationPanel accessToken={accessToken} onChange={(action) => change.mutate(action)} />}
            </Box>
          </Paper>
        )}
        <Typography className="security-note" variant="caption">The portal only presents authorized actions. Every operation is independently authorized by the Identity Admin API.</Typography>
      </Container>
    </Box>
  );
}

function UsersPanel({ accessToken, onChange }: { accessToken: string; onChange: (action: Action) => void }) {
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const users = useData<IdentityUser[]>(`/api/admin/users?first=0&max=100${query ? `&search=${encodeURIComponent(query)}` : ""}`, accessToken);
  return (
    <Stack spacing={3}>
      <PanelHeading eyebrow="DIRECTORY" title="People" description="Create identities, maintain profile data, assign business roles, and disable access." />
      <FormCard title="Create user">
        <form className="form-grid" onSubmit={(event) => createUser(event, onChange)}>
          <TextField label="Username" name="username" required />
          <TextField label="Email" name="email" required type="email" />
          <TextField label="First name" name="firstName" />
          <TextField label="Last name" name="lastName" />
          <TextField className="wide-field" helperText="Optional non-administrative realm roles, separated by commas." label="Initial roles" name="roles" />
          <Button startIcon={<AddRoundedIcon />} type="submit" variant="contained">Create user</Button>
        </form>
      </FormCard>
      <FormCard title="Update profile or roles">
        <form className="form-grid" onSubmit={(event) => updateUser(event, onChange)}>
          <TextField label="User ID" name="userId" required />
          <TextField label="Email" name="email" required type="email" />
          <TextField label="First name" name="firstName" />
          <TextField label="Last name" name="lastName" />
          <Button type="submit" variant="outlined">Update profile</Button>
        </form>
        <form className="form-grid secondary-form" onSubmit={(event) => assignRoles(event, onChange)}>
          <TextField label="User ID" name="userId" required />
          <TextField className="wide-field" helperText="Replaces the current assignable role set." label="Roles (comma-separated)" name="roles" />
          <Button type="submit" variant="outlined">Save roles</Button>
        </form>
      </FormCard>
      <Box className="list-heading">
        <Typography component="h2" variant="h2">Directory</Typography>
        <form className="search-form" onSubmit={(event) => { event.preventDefault(); setQuery(search.trim()); }}>
          <TextField aria-label="Search users" onChange={(event) => setSearch(event.target.value)} placeholder="Search people" size="small" value={search} />
          <Button type="submit" variant="outlined">Search</Button>
        </form>
      </Box>
      <ResultState loading={users.isLoading} error={users.error} empty={!users.data?.length} emptyText="No users found. Create an identity above or adjust your search." />
      {users.data && users.data.length > 0 && (
        <Box className="table-wrap">
          <table className="data-table">
            <thead><tr><th>User</th><th>Email</th><th>Roles</th><th>Status</th><th>Actions</th></tr></thead>
            <tbody>{users.data.map((user) => (
              <tr key={user.id}>
                <td><strong>{user.username}</strong><small>{user.id}</small></td>
                <td>{user.email || "—"}</td>
                <td>{user.roles?.length ? user.roles.map((role) => <Chip className="role-chip" key={role} label={role} size="small" />) : "—"}</td>
                <td><Chip color={user.enabled ? "success" : "default"} label={user.enabled ? "Enabled" : "Disabled"} size="small" /></td>
                <td><Stack className="row-actions" direction="row" spacing={1}>
                  {user.enabled && <Button color="error" onClick={() => confirmAction(`Disable ${user.username}?`, () => onChange({ path: `/api/admin/users/${encodeURIComponent(user.id)}/disable` }))} size="small">Disable</Button>}
                  <Button onClick={() => onChange({ path: `/api/admin/users/${encodeURIComponent(user.id)}/password-setup-email` })} size="small" variant="text">Send setup email</Button>
                </Stack></td>
              </tr>
            ))}</tbody>
          </table>
        </Box>
      )}
    </Stack>
  );
}

function RolesPanel({ accessToken, onChange }: { accessToken: string; onChange: (action: Action) => void }) {
  const roles = useData<IdentityRole[]>("/api/admin/roles", accessToken);
  return (
    <Stack spacing={3}>
      <PanelHeading eyebrow="ACCESS MODEL" title="Realm roles" description="Define business roles separately from the protected Identity Admin operator roles." />
      <FormCard title="Create role">
        <form className="form-grid" onSubmit={(event) => submitForm(event, onChange, "/api/admin/roles", "POST", (data) => ({ name: text(data, "name"), description: text(data, "description") }))}>
          <TextField label="Role name" name="name" required />
          <TextField label="Description" name="description" />
          <Button startIcon={<AddRoundedIcon />} type="submit" variant="contained">Create role</Button>
        </form>
      </FormCard>
      <ResultState loading={roles.isLoading} error={roles.error} empty={!roles.data?.length} emptyText="No roles are available." />
      {roles.data && <Box className="table-wrap"><table className="data-table"><thead><tr><th>Role</th><th>Description</th><th>Action</th></tr></thead><tbody>
        {roles.data.map((role) => <tr key={role.id}>
          <td><strong>{role.name}</strong></td><td>{role.description || "—"}</td>
          <td><Button color="error" onClick={() => confirmAction(`Delete role ${role.name}?`, () => onChange({ path: `/api/admin/roles/${encodeURIComponent(role.name)}`, method: "DELETE" }))} size="small">Delete</Button></td>
        </tr>)}
      </tbody></table></Box>}
      <FormCard title="Update role description">
        <form className="form-grid" onSubmit={(event) => submitForm(event, onChange, "", "PUT", (data) => ({ description: text(data, "description") }), `/api/admin/roles/${encodeURIComponent(formValue(event, "name"))}`)}>
          <TextField label="Role name" name="name" required />
          <TextField label="New description" name="description" />
          <Button type="submit" variant="outlined">Update role</Button>
        </form>
      </FormCard>
    </Stack>
  );
}

function ClientsPanel({ accessToken, onChange }: { accessToken: string; onChange: (action: Action) => void }) {
  const clients = useData<IdentityClient[]>("/api/admin/clients?first=0&max=100", accessToken);
  const [created, setCreated] = useState<IdentityClientCreated | null>(null);
  return (
    <Stack spacing={3}>
      <PanelHeading eyebrow="APPLICATION ACCESS" title="OIDC clients" description="Register clients through constrained templates; arbitrary Keycloak settings and browser-visible secrets are not supported." />
      <FormCard title="Create from approved template">
        <form className="form-grid" onSubmit={(event) => {
          event.preventDefault();
          const data = new FormData(event.currentTarget);
          const template = text(data, "template");
          const redirectUris = text(data, "redirectUris").split(/\r?\n/).map((value) => value.trim()).filter(Boolean);
          setCreated(null);
          onChange({
            path: "/api/admin/clients",
            body: { clientId: text(data, "clientId"), template, redirectUris },
            onResult: (result) => setCreated(result as IdentityClientCreated),
          });
        }}>
          <TextField label="Client ID" name="clientId" required />
          <TextField label="Template" name="template" select defaultValue="PublicPkce" required>
            <MenuItem value="PublicPkce">Public browser / PKCE</MenuItem>
            <MenuItem value="ConfidentialService">Confidential service</MenuItem>
          </TextField>
          <TextField className="wide-field" helperText="One exact URI per line; loopback HTTP is allowed only for local development. Leave empty for service clients." label="Redirect URIs" multiline minRows={2} name="redirectUris" />
          <Button startIcon={<AddRoundedIcon />} type="submit" variant="contained">Create client</Button>
        </form>
      </FormCard>
      {created?.secretReference && <Alert severity="success">Confidential credential stored server-side. Reference: <strong>{created.secretReference}</strong>. The secret is never returned to or stored in this portal.</Alert>}
      <ResultState loading={clients.isLoading} error={clients.error} empty={!clients.data?.length} emptyText="No clients found." />
      {clients.data && <Box className="table-wrap"><table className="data-table"><thead><tr><th>Client</th><th>Type</th><th>Authentication</th></tr></thead><tbody>
        {clients.data.map((client) => <tr key={client.clientId}><td><strong>{client.clientId}</strong><small>{client.name}</small></td><td>{client.publicClient ? "Public PKCE" : "Confidential"}</td><td>{client.serviceAccountsEnabled ? "Service account enabled" : "No service account"}</td></tr>)}
      </tbody></table></Box>}
      {created && <Alert severity="info">Created {created.client.clientId}. Record only the safe metadata and secret-store reference; this response contains no client secret.</Alert>}
    </Stack>
  );
}

function AuthorizationPanel({ accessToken, onChange }: { accessToken: string; onChange: (action: Action) => void }) {
  const resources = useData<AuthorizationResource[]>("/api/admin/authorization/resources", accessToken);
  const scopes = useData<AuthorizationScope[]>("/api/admin/authorization/scopes", accessToken);
  const policies = useData<AuthorizationPolicy[]>("/api/admin/authorization/policies", accessToken);
  const permissions = useData<AuthorizationPermission[]>("/api/admin/authorization/permissions", accessToken);
  const busy = resources.isLoading || scopes.isLoading || policies.isLoading || permissions.isLoading;
  const error = resources.error ?? scopes.error ?? policies.error ?? permissions.error;
  return (
    <Stack spacing={3}>
      <PanelHeading eyebrow="FINE-GRAINED ACCESS" title="Authorization Services" description="Build resource → scope → role policy → permission relationships. These policies affect only APIs that explicitly enforce them." />
      {error && <Alert severity="error">{error.message}</Alert>}
      {busy && <LinearProgressLabel />}
      <div className="authorization-grid">
        <FormCard title="Resource">
          <form className="stack-form" onSubmit={(event) => submitUpsertForm(event, onChange, "/api/admin/authorization/resources", "resourceId", (data) => ({
            name: text(data, "name"), displayName: text(data, "displayName"), type: text(data, "type") || null,
            uris: list(text(data, "uris")), scopes: list(text(data, "scopes")),
          }))}>
            <TextField helperText="Leave empty to create; supply an existing ID to update." label="Resource ID (optional)" name="resourceId" />
            <TextField label="Name" name="name" required />
            <TextField label="Display name" name="displayName" />
            <TextField label="Resource type" name="type" />
            <TextField helperText="Relative paths, one per line." label="URIs" multiline minRows={2} name="uris" required />
            <TextField helperText="Scopes, comma-separated." label="Scopes" name="scopes" required />
            <Button type="submit" variant="contained">Create resource</Button>
          </form>
        </FormCard>
        <FormCard title="Scope">
          <form className="stack-form" onSubmit={(event) => submitUpsertForm(event, onChange, "/api/admin/authorization/scopes", "scopeId", (data) => ({ name: text(data, "name") }))}>
            <TextField helperText="Leave empty to create; supply an existing ID to update." label="Scope ID (optional)" name="scopeId" />
            <TextField label="Scope name" name="name" required />
            <Button type="submit" variant="contained">Create scope</Button>
          </form>
        </FormCard>
        <FormCard title="Role policy">
          <form className="stack-form" onSubmit={(event) => submitUpsertForm(event, onChange, "/api/admin/authorization/policies/roles", "policyId", (data) => ({ name: text(data, "name"), roleName: text(data, "roleName") }))}>
            <TextField helperText="Leave empty to create; supply an existing ID to update." label="Policy ID (optional)" name="policyId" />
            <TextField label="Policy name" name="name" required />
            <TextField label="Existing realm role" name="roleName" required />
            <Button type="submit" variant="contained">Create policy</Button>
          </form>
        </FormCard>
        <FormCard title="Scope permission">
          <form className="stack-form" onSubmit={(event) => submitUpsertForm(event, onChange, "/api/admin/authorization/permissions/scopes", "permissionId", (data) => ({
            name: text(data, "name"), resourceId: text(data, "resourceId"), scopeName: text(data, "scopeName"), policyIds: list(text(data, "policyIds")),
          }))}>
            <TextField helperText="Leave empty to create; supply an existing ID to update." label="Permission ID (optional)" name="permissionId" />
            <TextField label="Permission name" name="name" required />
            <TextField label="Resource ID" name="resourceId" required />
            <TextField label="Scope name" name="scopeName" required />
            <TextField helperText="Policy IDs, comma-separated." label="Policy IDs" name="policyIds" required />
            <Button type="submit" variant="contained">Create permission</Button>
          </form>
        </FormCard>
      </div>
      <div className="authorization-grid">
        <AuthorizationList title="Resources" items={resources.data?.map((item) => ({ id: item.id, name: item.name, detail: item.scopes?.map((scope) => scope.name).join(", ") || "No scopes" })) ?? []} onDelete={(id) => onChange({ path: `/api/admin/authorization/resources/${encodeURIComponent(id)}`, method: "DELETE" })} />
        <AuthorizationList title="Scopes" items={scopes.data?.map((item) => ({ id: item.id, name: item.name, detail: "Authorization scope" })) ?? []} onDelete={(id) => onChange({ path: `/api/admin/authorization/scopes/${encodeURIComponent(id)}`, method: "DELETE" })} />
        <AuthorizationList title="Policies" items={policies.data?.map((item) => ({ id: item.id, name: item.name, detail: item.type })) ?? []} onDelete={(id) => onChange({ path: `/api/admin/authorization/policies/${encodeURIComponent(id)}`, method: "DELETE" })} />
        <AuthorizationList title="Permissions" items={permissions.data?.map((item) => ({ id: item.id, name: item.name, detail: `${item.type}${item.scopes?.length ? ` · ${item.scopes.join(", ")}` : ""}` })) ?? []} onDelete={(id) => onChange({ path: `/api/admin/authorization/permissions/${encodeURIComponent(id)}`, method: "DELETE" })} />
      </div>
    </Stack>
  );
}

function AuthorizationList({ title, items, onDelete }: { title: string; items: { id: string; name: string; detail: string }[]; onDelete: (id: string) => void }) {
  return (
    <Paper className="list-card" elevation={0}>
      <Typography component="h3" variant="h3">{title} <Chip label={items.length} size="small" /></Typography>
      {items.length === 0 ? <Typography color="text.secondary" variant="body2">No {title.toLowerCase()} configured.</Typography> : items.map((item) => (
        <Box className="list-item" key={item.id}>
          <Box minWidth={0}><Typography className="item-name">{item.name}</Typography><Typography className="item-detail" title={item.id}>{item.detail || item.id}</Typography></Box>
          <Tooltip title="Delete"><IconButton aria-label={`Delete ${item.name}`} color="error" onClick={() => confirmAction(`Delete ${item.name}?`, () => onDelete(item.id))} size="small">×</IconButton></Tooltip>
        </Box>
      ))}
    </Paper>
  );
}

function useData<T>(path: string, accessToken: string) {
  return useQuery<T, AdminApiError>({
    queryKey: ["identity-admin", path],
    queryFn: () => adminRequest<T>(accessToken, path),
    enabled: Boolean(accessToken),
  });
}

function FormCard({ title, children }: { title: string; children: ReactNode }) {
  return <Paper className="form-card" elevation={0}><Typography component="h2" variant="h3">{title}</Typography>{children}</Paper>;
}

function PanelHeading({ eyebrow, title, description }: { eyebrow: string; title: string; description: string }) {
  return <Box className="panel-heading"><Typography className="eyebrow">{eyebrow}</Typography><Typography component="h2" variant="h2">{title}</Typography><Typography color="text.secondary">{description}</Typography></Box>;
}

function ResultState({ loading, error, empty, emptyText }: { loading: boolean; error: Error | null; empty: boolean; emptyText: string }) {
  if (loading) return <LinearProgressLabel />;
  if (error) return <Alert severity="error">{error.message}</Alert>;
  if (empty) return <Alert severity="info">{emptyText}</Alert>;
  return null;
}

function LinearProgressLabel() {
  return <Stack alignItems="center" className="loading-state" direction="row" spacing={1}><CircularProgress size={18} /><Typography color="text.secondary" variant="body2">Loading secure identity data…</Typography></Stack>;
}

function LoadingState() {
  return <main className="auth-state"><CircularProgress aria-label="Loading sign-in state" /></main>;
}

function createUser(event: FormEvent<HTMLFormElement>, onChange: (action: Action) => void) {
  event.preventDefault();
  const data = new FormData(event.currentTarget);
  onChange({ path: "/api/admin/users", body: {
    username: text(data, "username"), email: text(data, "email"), firstName: text(data, "firstName"), lastName: text(data, "lastName"), roles: list(text(data, "roles")),
  } });
  event.currentTarget.reset();
}

function updateUser(event: FormEvent<HTMLFormElement>, onChange: (action: Action) => void) {
  event.preventDefault();
  const data = new FormData(event.currentTarget);
  const userId = encodeURIComponent(text(data, "userId"));
  onChange({ path: `/api/admin/users/${userId}`, method: "PUT", body: { email: text(data, "email"), firstName: text(data, "firstName"), lastName: text(data, "lastName") } });
  event.currentTarget.reset();
}

function assignRoles(event: FormEvent<HTMLFormElement>, onChange: (action: Action) => void) {
  event.preventDefault();
  const data = new FormData(event.currentTarget);
  const userId = encodeURIComponent(text(data, "userId"));
  onChange({ path: `/api/admin/users/${userId}/roles`, method: "PUT", body: { roles: list(text(data, "roles")) } });
  event.currentTarget.reset();
}

function submitForm(
  event: FormEvent<HTMLFormElement>,
  onChange: (action: Action) => void,
  path: string,
  method: string,
  createBody: (data: FormData) => unknown,
  getPath?: string,
) {
  event.preventDefault();
  const data = new FormData(event.currentTarget);
  onChange({ path: getPath ?? path, method, body: createBody(data) });
  event.currentTarget.reset();
}

function submitUpsertForm(
  event: FormEvent<HTMLFormElement>,
  onChange: (action: Action) => void,
  collectionPath: string,
  idField: string,
  createBody: (data: FormData) => unknown,
) {
  event.preventDefault();
  const data = new FormData(event.currentTarget);
  const id = text(data, idField);
  onChange({
    path: id ? `${collectionPath}/${encodeURIComponent(id)}` : collectionPath,
    method: id ? "PUT" : "POST",
    body: createBody(data),
  });
  event.currentTarget.reset();
}

function formValue(event: FormEvent<HTMLFormElement>, name: string) {
  return new FormData(event.currentTarget).get(name)?.toString() ?? "";
}

function text(data: FormData, key: string) {
  return data.get(key)?.toString().trim() ?? "";
}

function list(value: string) {
  return value.split(/[\r\n,]+/).map((item) => item.trim()).filter(Boolean);
}

function confirmAction(message: string, action: () => void) {
  if (window.confirm(message)) action();
}