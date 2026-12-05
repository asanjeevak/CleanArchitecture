import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { AuthProvider } from "react-oidc-context";
import { WebStorageStateStore } from "oidc-client-ts";
import { App } from "./App";
import { config } from "./config";
import "./styles.css";

const rootElement = document.getElementById("root");
if (!rootElement) throw new Error("The identity admin portal root element is missing.");

const queryClient = new QueryClient({
  defaultOptions: {
    queries: { staleTime: 15_000, retry: 1, refetchOnWindowFocus: false },
    mutations: { retry: 0 },
  },
});

createRoot(rootElement).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <AuthProvider
        authority={config.authority}
        client_id={config.clientId}
        onSigninCallback={() => window.history.replaceState({}, document.title, window.location.pathname)}
        post_logout_redirect_uri={`${window.location.origin}/`}
        redirect_uri={`${window.location.origin}/`}
        response_type="code"
        scope="openid profile email"
        userStore={new WebStorageStateStore({ store: window.sessionStorage })}
      >
        <App />
      </AuthProvider>
    </QueryClientProvider>
  </StrictMode>,
);