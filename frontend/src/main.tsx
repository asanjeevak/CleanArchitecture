import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { AuthProvider } from "react-oidc-context";
import { BrowserRouter } from "react-router-dom";
import { AppGate } from "./AppGate";
import { loadRuntimeConfig } from "./config";
import "./styles.css";

const rootElement = document.getElementById("root");
if (!rootElement) throw new Error("The storefront root element is missing.");
const root = createRoot(rootElement);
const queryClient = new QueryClient({
  defaultOptions: {
    queries: { staleTime: 30_000, retry: 1, refetchOnWindowFocus: false },
    mutations: { retry: 0 },
  },
});

async function startStorefront() {
  try {
    const config = await loadRuntimeConfig();
    root.render(
      <StrictMode>
        <QueryClientProvider client={queryClient}>
          <AuthProvider
            authority={config.authority.replace(/\/$/, "")}
            client_id={config.clientId}
            extraQueryParams={config.resource ? { resource: config.resource } : undefined}
            onSigninCallback={() => window.history.replaceState({}, document.title, window.location.pathname)}
            post_logout_redirect_uri={`${window.location.origin}/`}
            redirect_uri={`${window.location.origin}/`}
            response_type="code"
            scope={config.scopes}
          >
            <BrowserRouter>
              <AppGate />
            </BrowserRouter>
          </AuthProvider>
        </QueryClientProvider>
      </StrictMode>,
    );
  } catch (error) {
    root.render(
      <main className="startup-error">
          <div className="startup-error-inner">
            <h1>Storefront configuration required</h1>
            <p>{error instanceof Error ? error.message : "Unable to load application settings."}</p>
          </div>
      </main>,
    );
  }
}

void startStorefront();