import { lazy, Suspense } from "react";
import { useAuth } from "react-oidc-context";

const App = lazy(() => import("./App").then((module) => ({ default: module.App })));

export function AppGate() {
  const auth = useAuth();
  if (auth.isLoading) return <main className="startup-error"><p>Preparing sign-in…</p></main>;
  if (!auth.isAuthenticated) {
    return (
      <main className="startup-error">
        <div className="startup-error-inner">
          <p className="brand-label">Northstar Supply</p>
          <h1>Useful things, thoughtfully chosen.</h1>
          <p>Sign in securely to manage customers, explore the catalog, and place orders.</p>
          {auth.error && <p role="alert">{auth.error.message}</p>}
          <button className="signin-button" onClick={() => void auth.signinRedirect()} type="button">
            Sign in securely
          </button>
        </div>
      </main>
    );
  }

  return (
    <Suspense fallback={<main className="startup-error"><p>Loading your storefront…</p></main>}>
      <App />
    </Suspense>
  );
}